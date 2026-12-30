using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Max.Protocol;
using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Max;

/// <summary>
/// Аккаунт MAX. Работает так же, как веб-версия web.max.ru; протокол описан в docs/max-protocol.md.
/// </summary>
public sealed class MaxClient : IMessengerClient
{
    private const int RecentChatsCount = 40;
    private const int LongestReconnectDelaySeconds = 300;

    private readonly string _token;
    private readonly string _deviceId;
    private readonly MaxConfig _config;
    private readonly ILogger _logger;
    private readonly ILogger _connectionLogger;
    private readonly MaxFiles _files;
    private readonly MaxMessageConverter _converter;
    private readonly MaxIncomingMessages _incomingMessages;

    private MaxConnection? _connection; // null, пока вход не выполнен
    private bool _hasLoggedIn;

    private readonly Lock _messageIdLock = new();
    private long _lastClientMessageId;
    private readonly ConcurrentDictionary<long, bool> _sentClientMessageIds = new();

    public MaxClient(string name, string token, string deviceId, MaxConfig config, ILoggerFactory loggerFactory)
    {
        Name = name;
        _token = token;
        _deviceId = deviceId;
        _config = config;
        _logger = loggerFactory.CreateLogger<MaxClient>();
        _connectionLogger = loggerFactory.CreateLogger<MaxConnection>();
        _files = new MaxFiles(config);
        _converter = new MaxMessageConverter(this);
        _incomingMessages = new MaxIncomingMessages(config.InitialMessageCount, _converter, loggerFactory.CreateLogger<MaxIncomingMessages>());
    }

    public string Name { get; }

    public ChannelReader<ChatMessage> Messages => _incomingMessages.Queue;

    public event Action? Connected;

    public event Action<string>? Disconnected;

    internal long? OwnUserId { get; private set; }

    private MaxConnection Connection => _connection ?? throw new InvalidOperationException("нет соединения с MAX");

    // ---------- Связь ----------

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var failedAttempts = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            _hasLoggedIn = false;
            var problem = "соединение закрыто сервером";
            try
            {
                await StayConnectedAsync(cancellationToken);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not MessengerAuthException)
            {
                problem = ex.Message;
            }

            _logger.LogWarning("Нет связи с MAX: {Problem}", problem);
            if (_hasLoggedIn)
            {
                failedAttempts = 0;
                Disconnected?.Invoke(problem);
            }

            // Каждая неудачная попытка удваивает паузу: 5, 10, 20 ... 300 секунд.
            var delaySeconds = Math.Min(_config.ReconnectDelaySeconds * Math.Pow(2, failedAttempts), LongestReconnectDelaySeconds);
            failedAttempts++;
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // Подключается, входит в аккаунт и ждёт, пока связь не оборвётся.
    private async Task StayConnectedAsync(CancellationToken cancellationToken)
    {
        await using var connection = new MaxConnection(_config, HandleNotificationAsync, _connectionLogger, cancellationToken);
        _incomingMessages.HoldLiveMessages();
        try
        {
            await connection.OpenAsync();
            var recentChats = await LogInAsync(connection, cancellationToken);

            _connection = connection;
            _hasLoggedIn = true;
            Connected?.Invoke();

            await _incomingMessages.LoadMissedMessagesAsync(connection, recentChats, cancellationToken);
            await connection.WaitUntilClosedAsync();
        }
        finally
        {
            _connection = null;
        }
    }

    private async Task<List<ChatWithLastMessage>> LogInAsync(MaxConnection connection, CancellationToken cancellationToken)
    {
        var browser = new BrowserInfo(
            DeviceType: "WEB",
            PushDeviceType: "WEBPUSH",
            Locale: "ru",
            DeviceLocale: "ru",
            OsVersion: "Windows",
            DeviceName: "Chrome",
            HeaderUserAgent: _config.UserAgent,
            IsPwa: false,
            AppVersion: _config.AppVersion,
            Screen: "1920x1080 1.0x",
            Timezone: "Europe/Moscow");
        await connection.RequestAsync(MaxOpcode.Handshake, new HandshakeRequest(_deviceId, browser), cancellationToken);

        MaxFrame response;
        try
        {
            response = await connection.RequestAsync(
                MaxOpcode.Login,
                new LoginRequest(_token, RecentChatsCount, Interactive: true, ChatsSync: -1, ContactsSync: -1, PresenceSync: -1, DraftsSync: -1),
                cancellationToken);
        }
        catch (MaxApiException ex)
        {
            throw new MessengerAuthException($"{ex.Message}. Скопируйте свежий __oneme_auth из браузера.");
        }

        try
        {
            var login = response.ReadBody<LoginResponse>();
            OwnUserId = login.Profile?.Contact?.Id ?? login.Profile?.Id;
            _logger.LogInformation("Вход выполнен, мой ID: {UserId}", OwnUserId);
            return login.Chats ?? [];
        }
        catch (MaxApiException ex)
        {
            // Вход выполнен, поэтому работаем дальше: не будет только пропущенных сообщений.
            _logger.LogWarning("Не удалось прочитать список чатов: {Problem}", ex.Message);
            return [];
        }
    }

    private async Task HandleNotificationAsync(MaxConnection connection, MaxFrame frame)
    {
        switch (frame.Opcode)
        {
            case MaxOpcode.FileReadyNotification:
                _files.MarkReady(frame.ReadBody<FileReadyNotification>().FileId);
                break;

            case MaxOpcode.MessageNotification:
                var notification = frame.ReadBody<MessageNotification>();
                if (notification.Message is { Id: > 0 } message)
                {
                    await connection.ConfirmAsync(frame, new MessageReceivedConfirmation(notification.ChatId, message.Id));
                    _incomingMessages.AddLiveMessage(message with { ChatId = notification.ChatId });
                }

                break;
        }
    }

    // ---------- Отправка ----------

    public async Task<long> SendMessageAsync(
        long chatId,
        string text,
        IReadOnlyList<OutgoingAttachment> attachments,
        long? replyToMessageId,
        CancellationToken cancellationToken)
    {
        var uploaded = new List<object>();
        foreach (var attachment in attachments)
        {
            uploaded.Add(attachment.IsPhoto
                ? new PhotoToSend(await _files.UploadPhotoAsync(Connection, attachment, cancellationToken))
                : new FileToSend(await _files.UploadFileAsync(Connection, attachment, cancellationToken)));
        }

        // Запоминаем ID до отправки: MAX может прислать нам это сообщение раньше, чем ответит на запрос.
        var clientMessageId = CreateClientMessageId();
        _sentClientMessageIds[clientMessageId] = true;

        var reply = replyToMessageId is { } messageId ? new ReplyToSend(messageId) : null;
        var message = new MessageToSend(clientMessageId, text, Elements: [], Attaches: [.. uploaded], reply);
        var response = await Connection.RequestAsync<SendMessageResponse>(
            MaxOpcode.SendMessage,
            new SendMessageRequest(chatId, message, Notify: true),
            cancellationToken);
        return response.Message?.Id ?? throw new MaxApiException("MAX не вернул отправленное сообщение");
    }

    internal bool IsSentByBridge(MaxMessage message)
        => message.ClientMessageId is { } id && _sentClientMessageIds.ContainsKey(id);

    // Как и веб-версия, берём текущее время в миллисекундах, но следим, чтобы ID не повторялись.
    private long CreateClientMessageId()
    {
        lock (_messageIdLock)
        {
            _lastClientMessageId = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _lastClientMessageId + 1);
            return _lastClientMessageId;
        }
    }

    // ---------- Чаты, люди и файлы ----------

    public async Task<ChatInfo?> GetChatAsync(long chatId, CancellationToken cancellationToken)
    {
        var response = await Connection.RequestAsync<ChatsResponse>(MaxOpcode.GetChats, new ChatsRequest([chatId]), cancellationToken);
        return response.Chats?.FirstOrDefault() is { } chat
            ? new ChatInfo(chat.Id, chat.Title, IsDirect: chat.Type == "DIALOG")
            : null;
    }

    public async Task<string?> GetUserNameAsync(long userId, CancellationToken cancellationToken)
    {
        var response = await Connection.RequestAsync<ContactsResponse>(MaxOpcode.GetContacts, new ContactsRequest([userId]), cancellationToken);
        return response.Contacts?.FirstOrDefault()?.Names?.FirstOrDefault()?.Name;
    }

    public Task<HttpResponseMessage> OpenFileAsync(string url, CancellationToken cancellationToken)
        => _files.OpenAsync(url, cancellationToken);

    internal async Task<string?> GetFileUrlAsync(MaxMessage message, MaxAttachment file, CancellationToken cancellationToken)
    {
        var response = await Connection.RequestAsync<FileLinkResponse>(
            MaxOpcode.GetFileLink,
            new FileLinkRequest(message.ChatId, message.Id, file.FileId),
            cancellationToken);
        return response.Url;
    }

    // MAX отвечает списком ссылок по качеству, {"MP4_720": "...", "MP4_480": "..."}: берём лучшее.
    internal async Task<string?> GetVideoUrlAsync(MaxMessage message, MaxAttachment video, CancellationToken cancellationToken)
    {
        // Нужно, чтобы проверить на настоящем «кружке», верно ли мы его узнаём.
        _logger.LogInformation("Видео: videoType={VideoType}, {Width}x{Height}", video.VideoType, video.Width, video.Height);

        const string mp4 = "MP4_";
        var links = await Connection.RequestAsync<Dictionary<string, JsonElement>>(
            MaxOpcode.GetVideoLinks,
            new VideoLinksRequest(message.ChatId, message.Id, video.Token, video.VideoId),
            cancellationToken);
        return links
            .Where(link => link.Key.StartsWith(mp4) && link.Value.ValueKind == JsonValueKind.String)
            .OrderByDescending(link => int.TryParse(link.Key[mp4.Length..], out var quality) ? quality : 0)
            .Select(link => link.Value.GetString())
            .FirstOrDefault();
    }
}
