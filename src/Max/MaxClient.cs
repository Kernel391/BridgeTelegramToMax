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
public sealed class MaxClient : IMessengerClient, IChatHistory
{
    private const int RecentChatsCount = 40;
    private const int HistoryPageSize = 30;

    private readonly string _token;
    private readonly string _deviceId;
    private readonly MaxConfig _config;
    private readonly ILogger _logger;
    private readonly ILogger _connectionLogger;
    private readonly MaxFiles _files;
    private readonly MaxMessageConverter _converter;
    private readonly IncomingMessages _incomingMessages;

    private MaxConnection? _connection; // null, пока вход не выполнен

    private readonly Lock _messageIdLock = new();
    private long _lastClientMessageId;
    private readonly ConcurrentDictionary<long, bool> _sentClientMessageIds = new();

    public MaxClient(string name, string token, string deviceId, MaxConfig config, BridgeConfig bridgeConfig, ILoggerFactory loggerFactory)
    {
        Name = name;
        _token = token;
        _deviceId = deviceId;
        _config = config;
        _logger = loggerFactory.CreateLogger<MaxClient>();
        _connectionLogger = loggerFactory.CreateLogger<MaxConnection>();
        _files = new MaxFiles(config);
        _converter = new MaxMessageConverter(this);
        _incomingMessages = new IncomingMessages(this, bridgeConfig, loggerFactory.CreateLogger<IncomingMessages>());
    }

    public string Name { get; }

    public ChannelReader<ChatMessage> Messages => _incomingMessages.Queue;

    public long? OwnUserId { get; private set; }

    private MaxConnection Connection => _connection ?? throw new InvalidOperationException("нет соединения с MAX");

    // ---------- Связь ----------

    public async Task StayConnectedAsync(Action reportConnected, CancellationToken cancellationToken)
    {
        await using var connection = new MaxConnection(_config, HandleNotificationAsync, _connectionLogger, cancellationToken);
        _incomingMessages.HoldLiveMessages();
        try
        {
            await connection.OpenAsync();
            var newestMessages = await LogInAsync(connection, cancellationToken);

            _connection = connection;
            reportConnected();

            await _incomingMessages.LoadMissedMessagesAsync(newestMessages, cancellationToken);
            await connection.WaitUntilClosedAsync();
        }
        finally
        {
            _connection = null;
        }
    }

    // Возвращает последнее сообщение каждого из недавних чатов: MAX присылает их сразу при входе.
    private async Task<List<ChatMessage>> LogInAsync(MaxConnection connection, CancellationToken cancellationToken)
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
        catch (MessengerApiException ex)
        {
            throw new MessengerAuthException($"{ex.Message}. Скопируйте свежий __oneme_auth из браузера.");
        }

        try
        {
            var login = response.ReadBody<LoginResponse>();
            OwnUserId = login.Profile?.Contact?.Id ?? login.Profile?.Id;
            _logger.LogInformation("Вход выполнен, мой ID: {UserId}", OwnUserId);
            return (login.Chats ?? [])
                .Where(chat => chat.LastMessage is not null)
                .Select(chat => _converter.Convert(chat.LastMessage! with { ChatId = chat.Id }))
                .ToList();
        }
        catch (MessengerApiException ex)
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
                    _incomingMessages.AddLiveMessage(_converter.Convert(message with { ChatId = notification.ChatId }));
                }

                break;
        }
    }

    // ---------- История ----------

    public Task<List<ChatMessage>> GetLastMessagesAsync(long chatId, int count, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return GetHistoryAsync(new ChatHistoryRequest(chatId, now, Forward: 0, Backward: count), cancellationToken);
    }

    public Task<List<ChatMessage>> GetMessagesAfterAsync(long chatId, MessagePosition last, CancellationToken cancellationToken)
    {
        var from = last.SentAt.ToUnixTimeMilliseconds();
        return GetHistoryAsync(new ChatHistoryRequest(chatId, from, Forward: HistoryPageSize, Backward: 0), cancellationToken);
    }

    private async Task<List<ChatMessage>> GetHistoryAsync(ChatHistoryRequest request, CancellationToken cancellationToken)
    {
        var response = await Connection.RequestAsync<ChatHistoryResponse>(MaxOpcode.GetChatHistory, request, cancellationToken);
        return (response.Messages ?? []).Select(message => _converter.Convert(message with { ChatId = request.ChatId })).ToList();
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
        return response.Message?.Id ?? throw new MessengerApiException("MAX не вернул отправленное сообщение");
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

    public async Task<string?> GetChatTitleAsync(long chatId, CancellationToken cancellationToken)
    {
        var response = await Connection.RequestAsync<ChatsResponse>(MaxOpcode.GetChats, new ChatsRequest([chatId]), cancellationToken);
        return response.Chats?.FirstOrDefault()?.Title;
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

    internal async Task<string?> GetVideoUrlAsync(MaxMessage message, MaxAttachment video, CancellationToken cancellationToken)
    {
        // Нужно, чтобы проверить на настоящем «кружке», верно ли мы его узнаём.
        _logger.LogInformation("Видео: videoType={VideoType}, {Width}x{Height}", video.VideoType, video.Width, video.Height);

        var links = await Connection.RequestAsync<Dictionary<string, JsonElement>>(
            MaxOpcode.GetVideoLinks,
            new VideoLinksRequest(message.ChatId, message.Id, video.Token, video.VideoId),
            cancellationToken);
        return VideoLinks.ChooseBest(links);
    }
}
