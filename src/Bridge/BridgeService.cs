using System.Collections.Concurrent;
using System.Text.Json;
using BridgeTelegramToMax.Configuration;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Принимает сообщения Telegram. Команда /start в General запускает настройку: бот спрашивает токен и ID
/// устройства MAX и подключает аккаунт к этой теме. Остальные сообщения передаются мосту нужного аккаунта.
/// </summary>
public sealed class BridgeService(
    ITelegramBotClient bot,
    IOptions<MaxConfig> maxConfig,
    IOptions<TelegramConfig> telegramConfig,
    ILoggerFactory loggerFactory,
    ILogger<BridgeService> logger)
    : BackgroundService
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    private sealed record Setup(long UserId, string? Token);

    // Ключ: ID группы.
    private readonly ConcurrentDictionary<long, BridgeSession> _sessions = new();
    private readonly ConcurrentDictionary<long, Setup> _setups = new();
    private readonly object _saveLock = new();
    private string _connectionsPath = "";
    private string _botUsername = "";
    private CancellationToken _stoppingToken;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
        _connectionsPath = Path.Combine(telegramConfig.Value.StatePath, "connections.json");
        _botUsername = (await bot.GetMe(stoppingToken)).Username ?? "";

        foreach (var connection in LoadConnections())
        {
            CreateSession(connection);
        }

        bot.StartReceiving(
            updateHandler: HandleUpdateAsync,
            errorHandler: HandleTelegramErrorAsync,
            receiverOptions: new ReceiverOptions { AllowedUpdates = [UpdateType.Message] },
            cancellationToken: stoppingToken);
        logger.LogInformation("Telegram: бот @{Bot}, подключений: {Count}", _botUsername, _sessions.Count);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }

        await Task.WhenAll(_sessions.Values.Select(session => session.StopAsync()));
    }

    private async Task HandleUpdateAsync(ITelegramBotClient client, Update update, CancellationToken cancellationToken)
    {
        if (update.Message is not { From: { IsBot: false } user } message)
        {
            return;
        }

        var key = message.Chat.Id;
        if (message.MessageThreadId is null)
        {
            if (IsStartCommand(message.Text))
            {
                await BeginSetupAsync(message, user.Id, key, cancellationToken);
            }
            else if (message.Text is { } text && _setups.TryGetValue(key, out var setup) && setup.UserId == user.Id)
            {
                await ContinueSetupAsync(message, text, setup, key, cancellationToken);
            }
        }
        else if (_sessions.TryGetValue(key, out var session))
        {
            await session.Handler.HandleMessageAsync(client, message, cancellationToken);
        }
    }

    private bool IsStartCommand(string? text)
    {
        var command = text?.Split(' ', 2)[0];
        return command == "/start" || string.Equals(command, $"/start@{_botUsername}", StringComparison.OrdinalIgnoreCase);
    }

    private async Task BeginSetupAsync(Message message, long userId, long key, CancellationToken cancellationToken)
    {
        var error = await CheckSetupAllowedAsync(message, userId, cancellationToken);
        if (error is not null)
        {
            await ReplyAsync(message, $"❌ {error}", cancellationToken);
            return;
        }

        _setups[key] = new Setup(userId, null);
        await ReplyAsync(
            message,
            "Подключение аккаунта MAX к этой группе. Откройте web.max.ru, войдите в аккаунт, затем DevTools (F12) → Application → "
            + "Local Storage → https://web.max.ru.\n\nОтправьте значение ключа __oneme_auth (токен). Сообщение с ним бот удалит.",
            cancellationToken);
    }

    private async Task ContinueSetupAsync(Message message, string text, Setup setup, long key, CancellationToken cancellationToken)
    {
        try
        {
            await bot.DeleteMessage(message.Chat.Id, message.MessageId, cancellationToken);
        }
        catch (ApiRequestException)
        {
        }

        if (setup.Token is not { } token)
        {
            _setups[key] = setup with { Token = text.Trim() };
            await ReplyAsync(message, "Теперь отправьте значение ключа __oneme_device_id.", cancellationToken);
            return;
        }

        _setups.TryRemove(key, out _);
        await ReplyAsync(message, "Подключаюсь к MAX…", cancellationToken);
        var connection = new Connection
        {
            GroupChatId = message.Chat.Id,
            Token = token,
            DeviceId = text.Trim(),
        };
        _ = ConnectAsync(connection, key, message);
    }

    // Запускается без ожидания результата (бот не должен простаивать до 30 секунд), поэтому ошибки обрабатывает сам.
    private async Task ConnectAsync(Connection connection, long key, Message message)
    {
        try
        {
            Connection? previous = null;
            if (_sessions.TryRemove(key, out var oldSession))
            {
                previous = oldSession.Connection;
                connection.Id = previous.Id;
                await oldSession.StopAsync();
            }

            var session = CreateSession(connection, register: false);
            string? error;
            try
            {
                error = await session.Started.WaitAsync(ConnectTimeout);
            }
            catch (TimeoutException)
            {
                error = "MAX не ответил за 30 секунд";
            }

            if (error is null)
            {
                _sessions[key] = session;
                SaveConnections();
                return;
            }

            await session.StopAsync();
            await ReplyAsync(message, $"❌ Не удалось подключиться: {error}\nПодключение не сохранено, повторите /start.", CancellationToken.None);
            if (previous is not null)
            {
                CreateSession(previous);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось подключить аккаунт MAX к группе {ChatId}", key);
        }
    }

    // Настраивать подключение могут только администраторы группы с включёнными темами, где бот управляет темами.
    private async Task<string?> CheckSetupAllowedAsync(Message message, long userId, CancellationToken cancellationToken)
    {
        if (message.Chat.Type != ChatType.Supergroup)
        {
            return "Команду нужно выполнять в группе с включёнными темами (Topics).";
        }

        var group = await bot.GetChat(message.Chat.Id, cancellationToken);
        if (!group.IsForum)
        {
            return $"В группе «{group.Title}» не включены темы (Topics).";
        }

        var user = await bot.GetChatMember(group.Id, userId, cancellationToken);
        if (user is not (ChatMemberOwner or ChatMemberAdministrator))
        {
            return "Подключать аккаунт могут только администраторы группы.";
        }

        var botMember = await bot.GetChatMember(group.Id, (await bot.GetMe(cancellationToken)).Id, cancellationToken);
        var canManageTopics = botMember switch
        {
            ChatMemberOwner => true,
            ChatMemberAdministrator administrator => administrator.CanManageTopics == true,
            _ => false,
        };
        return canManageTopics ? null : $"Бот @{_botUsername} должен быть администратором группы с правом «Управление темами».";
    }

    private BridgeSession CreateSession(Connection connection, bool register = true)
    {
        var session = new BridgeSession(connection, bot, maxConfig.Value, telegramConfig.Value, loggerFactory);
        if (register)
        {
            _sessions[connection.GroupChatId] = session;
        }

        session.Start(_stoppingToken);
        return session;
    }

    private List<Connection> LoadConnections()
    {
        try
        {
            return File.Exists(_connectionsPath)
                ? JsonSerializer.Deserialize<List<Connection>>(File.ReadAllText(_connectionsPath)) ?? []
                : [];
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось прочитать {Path}: подключения не загружены", _connectionsPath);
            return [];
        }
    }

    private void SaveConnections()
    {
        lock (_saveLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_connectionsPath))!);
            var temporaryPath = _connectionsPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_sessions.Values.Select(session => session.Connection)));
            File.Move(temporaryPath, _connectionsPath, overwrite: true);
        }
    }

    private Task ReplyAsync(Message message, string text, CancellationToken cancellationToken)
        => bot.SendMessage(message.Chat.Id, text, messageThreadId: message.MessageThreadId, cancellationToken: cancellationToken);

    private Task HandleTelegramErrorAsync(ITelegramBotClient client, Exception exception, HandleErrorSource source, CancellationToken cancellationToken)
    {
        logger.LogWarning(exception, "Ошибка приёма сообщений Telegram ({Source})", source);
        return Task.CompletedTask;
    }
}
