using System.Threading.Channels;
using BridgeTelegramToMax.Configuration;

namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// Входящие сообщения аккаунта. Следит, чтобы каждое новое сообщение попало в очередь один раз и по порядку, и после
/// обрыва связи догружает пропущенные. Рассчитывает на то, что ID сообщений в чате растут со временем.
/// </summary>
public sealed class IncomingMessages(IChatHistory history, BridgeConfig config, ILogger logger)
{
    private readonly Channel<ChatMessage> _queue = Channel.CreateUnbounded<ChatMessage>();
    private readonly Dictionary<long, MessagePosition> _lastMessageByChat = [];
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly Lock _lock = new();
    private List<ChatMessage>? _heldLiveMessages;
    private bool _recentMessagesShown;

    public ChannelReader<ChatMessage> Queue => _queue.Reader;

    /// <summary>
    /// Придерживает живые сообщения до конца <see cref="LoadMissedMessagesAsync"/>. Иначе они обогнали бы пропущенные,
    /// и те показались бы уже прочитанными.
    /// </summary>
    public void HoldLiveMessages()
    {
        lock (_lock)
        {
            _heldLiveMessages = [];
        }
    }

    public void AddLiveMessage(ChatMessage message)
    {
        lock (_lock)
        {
            if (_heldLiveMessages is not null)
            {
                _heldLiveMessages.Add(message);
            }
            else
            {
                Publish(message);
            }
        }
    }

    /// <param name="newestMessages">Последнее сообщение каждого из недавних чатов.</param>
    public async Task LoadMissedMessagesAsync(IReadOnlyList<ChatMessage> newestMessages, CancellationToken cancellationToken)
    {
        if (!_recentMessagesShown)
        {
            await ShowRecentMessagesAsync(newestMessages, cancellationToken);
            _recentMessagesShown = true;
        }

        foreach (var newest in newestMessages)
        {
            await LoadMissedMessagesOfChatAsync(newest, cancellationToken);
        }

        ReleaseLiveMessages();
    }

    // При первом подключении показывает последние сообщения недавних чатов. Начинает с менее свежих: тогда темы самых
    // свежих чатов окажутся в Telegram наверху.
    private async Task ShowRecentMessagesAsync(IReadOnlyList<ChatMessage> newestMessages, CancellationToken cancellationToken)
    {
        var recentChats = newestMessages.OrderByDescending(message => message.SentAt).Take(config.InitialChatCount).Reverse();
        foreach (var newest in recentChats)
        {
            try
            {
                PublishHistory(await history.GetLastMessagesAsync(newest.ChatId, config.InitialMessageCount, cancellationToken));
            }
            catch (Exception ex) when (ex is MessengerApiException or TimeoutException)
            {
                logger.LogWarning("Не удалось загрузить сообщения чата {ChatId}, беру только последнее: {Problem}", newest.ChatId, ex.Message);
                PublishHistory([newest]);
            }
        }
    }

    private async Task LoadMissedMessagesOfChatAsync(ChatMessage newest, CancellationToken cancellationToken)
    {
        if (!_lastMessageByChat.TryGetValue(newest.ChatId, out var last))
        {
            if (newest.SentAt < _startedAt)
            {
                _lastMessageByChat[newest.ChatId] = PositionOf(newest); // с запуска моста в чате ничего не писали
                return;
            }

            last = new MessagePosition(0, _startedAt);
        }

        try
        {
            while (newest.Id > last.MessageId)
            {
                var messages = await history.GetMessagesAfterAsync(newest.ChatId, last, cancellationToken);
                var missed = messages
                    .Where(message => message.Id > last.MessageId && message.SentAt >= last.SentAt)
                    .ToList();
                if (missed.Count == 0)
                {
                    return;
                }

                PublishHistory(missed);
                last = _lastMessageByChat[newest.ChatId];
            }
        }
        catch (Exception ex) when (ex is MessengerApiException or TimeoutException)
        {
            logger.LogWarning("Не удалось загрузить историю чата {ChatId}, беру только последнее сообщение: {Problem}", newest.ChatId, ex.Message);
            PublishHistory([newest]);
        }
    }

    private void ReleaseLiveMessages()
    {
        lock (_lock)
        {
            foreach (var message in _heldLiveMessages ?? [])
            {
                Publish(message);
            }

            _heldLiveMessages = null;
        }
    }

    // Сообщение из истории для нас новое, даже если его уже успели исправить. Удалённое показывать незачем.
    private void PublishHistory(IEnumerable<ChatMessage> messages)
    {
        foreach (var message in messages.OrderBy(message => message.Id))
        {
            var isRemoved = message.Status == ChatMessageStatus.Removed;
            Publish(message with { Status = ChatMessageStatus.New }, isHidden: isRemoved);
        }
    }

    // Скрытое сообщение в очередь не попадает, но считается увиденным.
    private void Publish(ChatMessage message, bool isHidden = false)
    {
        lock (_lock)
        {
            if (message.Status == ChatMessageStatus.New)
            {
                if (_lastMessageByChat.TryGetValue(message.ChatId, out var last) && message.Id <= last.MessageId)
                {
                    return; // уже было
                }

                _lastMessageByChat[message.ChatId] = PositionOf(message);
            }

            if (!isHidden && !message.IsService)
            {
                _queue.Writer.TryWrite(message);
            }
        }
    }

    private static MessagePosition PositionOf(ChatMessage message) => new(message.Id, message.SentAt);
}
