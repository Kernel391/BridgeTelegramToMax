using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Vk.Protocol;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Аккаунт ВК. Работает так же, как веб-версия vk.ru; протокол описан в docs/vk-protocol.md.
/// </summary>
internal sealed class VkClient : IMessengerClient, IChatHistory
{
    private const int RecentChatsCount = 40;
    private const int HistoryPageSize = 200;
    private const int MaxMessagesPerRequest = 100;
    private const long FirstGroupChatId = 2_000_000_000;

    private readonly VkLogin _login;
    private readonly VkApi _api;
    private readonly VkLongPoll _longPoll;
    private readonly VkFiles _files;
    private readonly VkMessageConverter _converter;
    private readonly IncomingMessages _incomingMessages;
    private readonly ConcurrentDictionary<long, bool> _sentRandomIds = new();

    public VkClient(string name, VkLogin login, VkConfig config, BridgeConfig bridgeConfig, ILoggerFactory loggerFactory)
    {
        Name = name;
        _login = login;
        _api = new VkApi(login, config);
        _longPoll = new VkLongPoll(_api, config, loggerFactory.CreateLogger<VkLongPoll>());
        _files = new VkFiles(_api, config);
        _converter = new VkMessageConverter(this, config.SiteUrl);
        _incomingMessages = new IncomingMessages(this, bridgeConfig, loggerFactory.CreateLogger<IncomingMessages>());
    }

    public string Name { get; }

    public long? OwnUserId => _login.UserId;

    public ChannelReader<ChatMessage> Messages => _incomingMessages.Queue;

    // ---------- Связь ----------

    // Работает, пока один из запросов не завершится ошибкой.
    public async Task StayConnectedAsync(Action reportConnected, CancellationToken cancellationToken)
    {
        await _longPoll.ConnectAsync(cancellationToken);
        reportConnected();

        while (true)
        {
            // Адрес сервера уже взят, поэтому то, что придёт во время загрузки, мы получим следующим запросом.
            await LoadMissedMessagesAsync(cancellationToken);
            while (await _longPoll.WaitForEventsAsync(cancellationToken) is { } events)
            {
                await HandleEventsAsync(events, cancellationToken);
            }

            await _longPoll.ConnectAsync(cancellationToken);
        }
    }

    private async Task LoadMissedMessagesAsync(CancellationToken cancellationToken)
    {
        var conversations = await _api.RequestAsync<VkItems<VkConversation>>(
            "messages.getConversations",
            cancellationToken,
            ("count", RecentChatsCount));
        var newestMessages = (conversations.Items ?? []).Select(conversation => conversation.LastMessage).OfType<VkMessage>();
        await _incomingMessages.LoadMissedMessagesAsync(newestMessages.Select(_converter.Convert).ToList(), cancellationToken);
    }

    private async Task HandleEventsAsync(List<VkEvent> events, CancellationToken cancellationToken)
    {
        // Новые сообщения запрашиваем вместе: иначе десяток пересланных подряд занял бы несколько секунд.
        foreach (var messageIds in events.OfType<MessageArrived>().Select(arrived => arrived.MessageId).Chunk(MaxMessagesPerRequest))
        {
            var messages = await FindMessagesAsync("messages.getById", cancellationToken, ("message_ids", string.Join(',', messageIds)));
            foreach (var message in messages.OrderBy(message => message.NumberInChat))
            {
                _incomingMessages.AddLiveMessage(_converter.Convert(message));
            }
        }

        foreach (var edited in events.OfType<MessageEdited>())
        {
            await HandleEditAsync(edited, cancellationToken);
        }

        foreach (var removed in events.OfType<MessageRemoved>())
        {
            _incomingMessages.AddLiveMessage(new ChatMessage
            {
                Id = removed.NumberInChat,
                ChatId = removed.ChatId,
                Status = ChatMessageStatus.Removed,
            });
        }
    }

    // ВК присылает это событие и тогда, когда сам добавил к сообщению превью ссылки или расшифровку голосового. Время
    // правки появляется, только если сообщение исправил человек.
    private async Task HandleEditAsync(MessageEdited edited, CancellationToken cancellationToken)
    {
        var messages = await FindMessagesAsync(
            "messages.getByConversationMessageId",
            cancellationToken,
            ("peer_id", edited.ChatId),
            ("conversation_message_ids", edited.NumberInChat));
        foreach (var message in messages.Where(message => message.UpdateTime is not null))
        {
            _incomingMessages.AddLiveMessage(_converter.Convert(message) with { Status = ChatMessageStatus.Edited });
        }
    }

    // ---------- История ----------

    public Task<List<ChatMessage>> GetLastMessagesAsync(long chatId, int count, CancellationToken cancellationToken)
        => GetHistoryAsync(chatId, offset: 0, count, cancellationToken);

    // ВК отдаёт историю от новых к старым, поэтому читаем её страницами, пока не дойдём до уже известного места.
    public async Task<List<ChatMessage>> GetMessagesAfterAsync(long chatId, MessagePosition last, CancellationToken cancellationToken)
    {
        var messages = new List<ChatMessage>();
        while (true)
        {
            var page = await GetHistoryAsync(chatId, offset: messages.Count, HistoryPageSize, cancellationToken);
            messages.AddRange(page);
            if (page.Count < HistoryPageSize || page[^1].Id <= last.MessageId || page[^1].SentAt < last.SentAt)
            {
                return messages;
            }
        }
    }

    private async Task<List<ChatMessage>> GetHistoryAsync(long chatId, int offset, int count, CancellationToken cancellationToken)
    {
        var messages = await FindMessagesAsync("messages.getHistory", cancellationToken, ("peer_id", chatId), ("offset", offset), ("count", count));
        return messages.Select(_converter.Convert).ToList();
    }

    private async Task<List<VkMessage>> FindMessagesAsync(string method, CancellationToken cancellationToken, params (string, object?)[] parameters)
    {
        var response = await _api.RequestAsync<VkItems<VkMessage>>(method, cancellationToken, parameters);
        return response.Items ?? [];
    }

    // ---------- Отправка ----------

    public async Task<long> SendMessageAsync(
        long chatId,
        string text,
        IReadOnlyList<OutgoingAttachment> attachments,
        long? replyToMessageId,
        CancellationToken cancellationToken)
    {
        var uploaded = new List<string>();
        foreach (var attachment in attachments)
        {
            uploaded.Add(await _files.UploadAsync(attachment, chatId, cancellationToken));
        }

        var reply = replyToMessageId is null
            ? null
            : JsonSerializer.Serialize(new { peer_id = chatId, conversation_message_ids = new[] { replyToMessageId }, is_reply = true });

        // Запоминаем число до отправки: событие о нашем сообщении может прийти раньше, чем ответ на запрос.
        var randomId = Random.Shared.Next(1, int.MaxValue);
        _sentRandomIds[randomId] = true;

        var sentMessage = await _api.RequestAsync<VkSentMessage>(
            "messages.send",
            cancellationToken,
            ("peer_id", chatId),
            ("random_id", randomId),
            ("message", text),
            ("attachment", uploaded.Count == 0 ? null : string.Join(',', uploaded)),
            ("forward", reply));
        return sentMessage.NumberInChat;
    }

    internal bool IsSentByBridge(VkMessage message) => message.RandomId is { } id && _sentRandomIds.ContainsKey(id);

    // ---------- Чаты, люди и файлы ----------

    public async Task<string?> GetChatTitleAsync(long chatId, CancellationToken cancellationToken)
    {
        if (chatId == OwnUserId)
        {
            return "Избранное";
        }

        if (chatId < FirstGroupChatId)
        {
            return await GetUserNameAsync(chatId, cancellationToken);
        }

        var chats = await _api.RequestAsync<VkItems<VkConversationInfo>>("messages.getConversationsById", cancellationToken, ("peer_ids", chatId));
        return chats.Items?.FirstOrDefault()?.ChatSettings?.Title;
    }

    // У людей ID положительные, у сообществ отрицательные.
    public async Task<string?> GetUserNameAsync(long userId, CancellationToken cancellationToken)
    {
        if (userId < 0)
        {
            var response = await _api.RequestAsync<VkGroups>("groups.getById", cancellationToken, ("group_ids", -userId));
            return response.Groups?.FirstOrDefault()?.Name;
        }

        var users = await _api.RequestAsync<List<VkUser>>("users.get", cancellationToken, ("user_ids", userId));
        return users.FirstOrDefault() is { } user ? $"{user.FirstName} {user.LastName}".Trim() : null;
    }

    public Task<HttpResponseMessage> OpenFileAsync(string url, CancellationToken cancellationToken) => _files.OpenAsync(url, cancellationToken);

    // Ссылки на сам файл есть в сообщении не всегда, тогда спрашиваем их отдельно.
    internal async Task<string?> GetVideoUrlAsync(VkVideo video, CancellationToken cancellationToken)
    {
        if (video.LinkMp4 is not null)
        {
            return video.LinkMp4;
        }

        if (video.Files is not null && VideoLinks.ChooseBest(video.Files) is { } url)
        {
            return url;
        }

        var id = new VkFileId(video.OwnerId, video.Id, video.AccessKey);
        var videos = await _api.RequestAsync<VkItems<VkVideo>>("video.get", cancellationToken, ("videos", id));
        return videos.Items?.FirstOrDefault()?.Files is { } files ? VideoLinks.ChooseBest(files) : null;
    }
}
