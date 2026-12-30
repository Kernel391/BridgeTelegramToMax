using BridgeTelegramToMax.Accounts;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Storage;
using BridgeTelegramToMax.Telegram;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Мост между одним аккаунтом мессенджера и одной группой Telegram.
/// </summary>
public sealed class AccountBridge
{
    private const int ForwardAttempts = 3;

    private readonly IMessengerClient _client;
    private readonly ConnectionKeeper _connectionKeeper;
    private readonly GeneralTopic _general;
    private readonly MessagesToTelegram _toTelegram;
    private readonly MessagesFromTelegram _fromTelegram;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource<string?> _login = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _running = Task.CompletedTask;

    public AccountBridge(
        Account account,
        IMessenger messenger,
        ITelegramBotClient bot,
        TelegramConfig telegramConfig,
        BridgeConfig bridgeConfig,
        Action saveAccounts,
        ILoggerFactory loggerFactory)
    {
        Account = account;
        Messenger = messenger;
        _logger = loggerFactory.CreateLogger<AccountBridge>();
        using var _ = BeginLogScope();

        _client = messenger.CreateClient(account, saveAccounts);
        _connectionKeeper = new ConnectionKeeper(_client, bridgeConfig.ReconnectDelaySeconds, loggerFactory.CreateLogger<ConnectionKeeper>());

        var folder = Path.Combine(telegramConfig.StatePath, account.Id);
        var topics = new TopicStore(folder, loggerFactory.CreateLogger<TopicStore>());
        var links = new MessageLinks(folder, loggerFactory.CreateLogger<MessageLinks>());
        var group = new TelegramGroup(bot, account.GroupId);
        var attachments = new AttachmentsToTelegram(group, _client, telegramConfig.MaxUploadMegabytes, loggerFactory.CreateLogger<AttachmentsToTelegram>());
        _general = new GeneralTopic(group, loggerFactory.CreateLogger<GeneralTopic>());
        _toTelegram = new MessagesToTelegram(group, _client, attachments, topics, links, loggerFactory.CreateLogger<MessagesToTelegram>());
        _fromTelegram = new MessagesFromTelegram(group, _client, topics, links, loggerFactory.CreateLogger<MessagesFromTelegram>());
    }

    public Account Account { get; }

    public IMessenger Messenger { get; }

    public void Start()
    {
        using var _ = BeginLogScope();

        _connectionKeeper.Connected += HandleConnected;
        _connectionKeeper.Disconnected += problem =>
            _general.Post($"⚠️ Соединение с {_client.Name} потеряно: {Html.Escape(problem)}. Переподключаюсь…");
        _running = Task.WhenAll(KeepConnectedAsync(), ForwardMessagesAsync(), _general.SendPostedAsync(_stopping.Token));
    }

    public async Task StopAsync()
    {
        await _stopping.CancelAsync();
        await _running;
    }

    /// <summary>
    /// Ждёт первого входа в аккаунт. Возвращает null, если он удался, иначе причину.
    /// </summary>
    public async Task<string?> WaitForLoginAsync(TimeSpan timeout)
    {
        try
        {
            return await _login.Task.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            return $"{_client.Name} не ответил за {timeout.TotalSeconds} секунд";
        }
    }

    public async Task SendToMessengerAsync(Message message, CancellationToken cancellationToken)
    {
        using var _ = BeginLogScope();
        await _fromTelegram.SendAsync(message, cancellationToken);
    }

    // Добавляет мессенджер и группу ко всем записям журнала, в том числе из задач, которые запущены внутри.
    private IDisposable? BeginLogScope()
        => _logger.BeginScope("{Messenger}, группа «{GroupTitle}» ({GroupId})", Messenger.Name, Account.GroupTitle, Account.GroupId);

    private void HandleConnected()
    {
        var isFirstLogin = _login.TrySetResult(null);
        _general.Post(isFirstLogin
            ? $"✅ Мост запущен, {_client.Name} подключён"
            : $"✅ Соединение с {_client.Name} восстановлено");
    }

    private async Task KeepConnectedAsync()
    {
        try
        {
            await _connectionKeeper.RunAsync(_stopping.Token);
        }
        catch (MessengerAuthException ex)
        {
            _logger.LogError("Данные для входа не приняты: {Problem}", ex.Message);
            _login.TrySetResult(ex.Message);
            _general.Post(
                $"🛑 {_client.Name} отклонил данные для входа: {Html.Escape(ex.Message)}\nОтправьте /start в General и введите новые данные.");
        }
    }

    private async Task ForwardMessagesAsync()
    {
        try
        {
            await foreach (var message in _client.Messages.ReadAllAsync(_stopping.Token))
            {
                await ForwardMessageAsync(message);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Одно неудачное сообщение не должно остановить остальные: после трёх попыток сообщаем о нём и идём дальше.
    private async Task ForwardMessageAsync(ChatMessage message)
    {
        using var _ = _logger.BeginScope("чат {ChatId}, сообщение {MessageId}", message.ChatId, message.Id);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _toTelegram.ForwardAsync(message, _stopping.Token);
                return;
            }
            catch (Exception ex) when (!_stopping.IsCancellationRequested)
            {
                _logger.LogError(ex, "Не удалось переслать сообщение, попытка {Attempt}", attempt);
                if (attempt == ForwardAttempts)
                {
                    _general.Post(
                        $"❌ Не удалось переслать сообщение {_client.Name} (чат {message.ChatId}, сообщение {message.Id}): {Html.Escape(ex.Message)}");
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), _stopping.Token);
            }
        }
    }
}
