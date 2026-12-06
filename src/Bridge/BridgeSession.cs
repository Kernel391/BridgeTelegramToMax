using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.MaxConnector;
using BridgeTelegramToMax.MaxConnector.Entities.Common;
using BridgeTelegramToMax.MaxConnector.Exceptions;
using Telegram.Bot;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Мост одного аккаунта MAX: держит соединение с MAX, пересылает его сообщения в темы группы и принимает
/// сообщения из тем для отправки в MAX. Об обрывах связи и ошибках пишет в тему General.
/// </summary>
public sealed class BridgeSession
{
    private const int ForwardAttempts = 3;

    private readonly MaxClient _maxClient;
    private readonly MaxToTelegramForwarder _forwarder;
    private readonly GeneralNotifier _notifier;
    private readonly ILogger<BridgeSession> _logger;
    private readonly TaskCompletionSource<string?> _started = new();
    private CancellationTokenSource? _cancellation;
    private Task _run = Task.CompletedTask;

    public BridgeSession(
        Connection connection,
        ITelegramBotClient bot,
        MaxConfig maxConfig,
        TelegramConfig telegramConfig,
        ILoggerFactory loggerFactory)
    {
        Connection = connection;
        _logger = loggerFactory.CreateLogger<BridgeSession>();
        _maxClient = new MaxClient(maxConfig, connection, loggerFactory.CreateLogger<MaxClient>());
        Topics = new TopicStore(Path.Combine(telegramConfig.StatePath, connection.Id), loggerFactory.CreateLogger<TopicStore>());
        _notifier = new GeneralNotifier(bot, connection, loggerFactory.CreateLogger<GeneralNotifier>());
        var mediaSender = new TelegramMediaSender(_maxClient, bot, telegramConfig, connection, loggerFactory.CreateLogger<TelegramMediaSender>());
        _forwarder = new MaxToTelegramForwarder(_maxClient, bot, mediaSender, Topics, connection, loggerFactory.CreateLogger<MaxToTelegramForwarder>());
        Handler = new TelegramToMaxHandler(_maxClient, Topics, loggerFactory.CreateLogger<TelegramToMaxHandler>());

        var wasConnected = false;
        _maxClient.Connected += () =>
        {
            _started.TrySetResult(null);
            _notifier.Post(wasConnected ? "✅ Соединение с MAX восстановлено" : "✅ Мост запущен, MAX подключён");
            wasConnected = true;
        };
        _maxClient.Disconnected += reason =>
            _notifier.Post($"⚠️ Соединение с MAX потеряно: {TelegramMediaSender.EscapeHtml(reason)}. Переподключаюсь…");
    }

    public Connection Connection { get; }

    public TopicStore Topics { get; }

    public TelegramToMaxHandler Handler { get; }

    /// <summary>
    /// Завершается при первом входе в MAX: null при успехе, иначе текст ошибки (MAX отклонил токен).
    /// </summary>
    public Task<string?> Started => _started.Task;

    public void Start(CancellationToken stoppingToken)
    {
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        _run = RunAsync(_cancellation.Token);
    }

    public async Task StopAsync()
    {
        _cancellation?.Cancel();
        await _run;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var notifierTask = _notifier.RunAsync(cancellationToken);
        var forwardingTask = ForwardMessagesAsync(cancellationToken);
        try
        {
            await _maxClient.RunAsync(cancellationToken);
        }
        catch (MaxAuthException ex)
        {
            _logger.LogError(message: ex.Message);
            _started.TrySetResult(ex.Message);
            await _notifier.SendAsync(
                $"🛑 MAX отклонил токен: {TelegramMediaSender.EscapeHtml(ex.Message)}\nОтправьте /start в General и введите новые данные.",
                CancellationToken.None);

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
        }

        await Task.WhenAll(forwardingTask, notifierTask);
    }

    private async Task ForwardMessagesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in _maxClient.Messages.ReadAllAsync(cancellationToken))
            {
                await ForwardWithRetryAsync(message, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Если не вышло переслать, сообщает об этом и идёт дальше: одно сообщение не должно останавливать остальные.
    private async Task ForwardWithRetryAsync(MaxMessage message, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _forwarder.ForwardAsync(message, cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Не удалось переслать сообщение MAX {MessageId} из чата {ChatId} (попытка {Attempt})", message.Id, message.ChatId, attempt);
                if (attempt >= ForwardAttempts)
                {
                    _notifier.Post(
                        $"❌ Не удалось переслать сообщение MAX (чат {message.ChatId}, сообщение {message.Id}): {TelegramMediaSender.EscapeHtml(ex.Message)}");
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), cancellationToken);
            }
        }
    }
}
