using BridgeTelegramToMax.Accounts;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace BridgeTelegramToMax.Telegram;

/// <summary>
/// Точка входа: получает всё, что происходит в группах Telegram. Сообщения из General передаёт настройке, а сообщения
/// из остальных тем мосту этой группы.
/// </summary>
public sealed class TelegramBot(ITelegramBotClient bot, AccountBridges bridges, AccountSetup setup, ILogger<TelegramBot> logger)
    : BackgroundService
{
    private string? _username;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _username = (await bot.GetMe(stoppingToken)).Username;
        logger.LogInformation("Бот @{Username} запущен", _username);

        bridges.StartSaved();
        bot.StartReceiving(
            HandleUpdateAsync,
            HandleErrorAsync,
            new ReceiverOptions { AllowedUpdates = [UpdateType.Message, UpdateType.CallbackQuery] },
            stoppingToken);

        await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await bridges.StopAllAsync();
    }

    private async Task HandleUpdateAsync(ITelegramBotClient _, Update update, CancellationToken cancellationToken)
    {
        try
        {
            await PassUpdateOnAsync(update, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            var group = (update.Message ?? update.CallbackQuery?.Message)?.Chat;
            logger.LogError(ex, "Группа «{GroupTitle}» ({GroupId}): не удалось обработать сообщение", group?.Title, group?.Id);
        }
    }

    private async Task PassUpdateOnAsync(Update update, CancellationToken cancellationToken)
    {
        if (update.CallbackQuery is { Message: not null } click)
        {
            await setup.HandleClickAsync(click, cancellationToken);
            return;
        }

        if (update.Message is not { } message || !IsFromPerson(message))
        {
            return;
        }

        var isInGeneral = message.MessageThreadId is null;
        if (isInGeneral && IsStartCommand(message.Text))
        {
            await setup.BeginAsync(message, cancellationToken);
        }
        else if (isInGeneral)
        {
            await setup.HandleAnswerAsync(message, cancellationToken);
        }
        else if (bridges.Find(message.Chat.Id) is { } bridge)
        {
            await bridge.SendToMessengerAsync(message, cancellationToken);
        }
    }

    // Анонимного администратора и того, кто пишет от имени канала, Telegram выдаёт за служебного бота. Узнать их можно по
    // SenderChat: там группа или канал, от имени которых написано сообщение.
    private static bool IsFromPerson(Message message)
        => message.From is { IsBot: false } || (message.SenderChat is not null && !message.IsAutomaticForward);

    private bool IsStartCommand(string? text)
    {
        var command = text?.Split(' ')[0];
        return command == "/start" || string.Equals(command, $"/start@{_username}", StringComparison.OrdinalIgnoreCase);
    }

    private Task HandleErrorAsync(ITelegramBotClient _, Exception exception, HandleErrorSource source, CancellationToken cancellationToken)
    {
        logger.LogWarning(exception, "Нет связи с Telegram ({Source})", source);
        return Task.CompletedTask;
    }
}
