using System.Threading.Channels;
using BridgeTelegramToMax.Max.Protocol;
using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Max;

/// <summary>
/// Входящие сообщения аккаунта. Следит, чтобы каждое новое сообщение попало в очередь один раз и по порядку, и после
/// обрыва связи догружает пропущенные. Рассчитывает на то, что ID сообщений в чате растут со временем.
/// </summary>
internal sealed class MaxIncomingMessages(int initialMessageCount, MaxMessageConverter converter, ILogger logger)
{
    private const int HistoryPageSize = 30;

    private sealed record LastMessage(long Id, long SentAtMs);

    private readonly Channel<ChatMessage> _queue = Channel.CreateUnbounded<ChatMessage>();
    private readonly Dictionary<long, LastMessage> _lastMessageByChat = [];
    private readonly long _startedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly Lock _lock = new();
    private List<MaxMessage>? _heldLiveMessages;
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

    public void AddLiveMessage(MaxMessage message)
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

    public async Task LoadMissedMessagesAsync(MaxConnection connection, List<ChatWithLastMessage> recentChats, CancellationToken cancellationToken)
    {
        if (!_recentMessagesShown)
        {
            await ShowRecentMessagesAsync(connection, recentChats, cancellationToken);
            _recentMessagesShown = true;
        }

        foreach (var chat in recentChats)
        {
            await LoadMissedMessagesOfChatAsync(connection, chat, cancellationToken);
        }

        ReleaseLiveMessages();
    }

    // При первом входе показывает несколько последних сообщений из всех чатов вместе.
    private async Task ShowRecentMessagesAsync(MaxConnection connection, List<ChatWithLastMessage> chats, CancellationToken cancellationToken)
    {
        if (initialMessageCount == 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var recentMessages = new List<MaxMessage>(); // от новых к старым
        foreach (var chat in chats.Where(chat => chat.LastMessage is not null).OrderByDescending(chat => chat.LastMessage!.SentAtMs))
        {
            var isEnough = recentMessages.Count >= initialMessageCount && chat.LastMessage!.SentAtMs < recentMessages[^1].SentAtMs;
            if (isEnough)
            {
                break; // в этом и следующих чатах всё старше уже набранного
            }

            try
            {
                var history = await GetHistoryAsync(connection, new ChatHistoryRequest(chat.Id, now, Forward: 0, Backward: initialMessageCount), cancellationToken);
                recentMessages = recentMessages.Concat(history.Where(message => message.Status != MaxMessage.Removed))
                    .OrderByDescending(message => message.SentAtMs)
                    .ThenByDescending(message => message.Id)
                    .Take(initialMessageCount)
                    .ToList();
            }
            catch (Exception ex) when (ex is MaxApiException or TimeoutException)
            {
                logger.LogWarning("Не удалось загрузить последние сообщения чата {ChatId}: {Problem}", chat.Id, ex.Message);
            }
        }

        foreach (var message in recentMessages.AsEnumerable().Reverse())
        {
            PublishAsNew(message);
        }
    }

    private async Task LoadMissedMessagesOfChatAsync(MaxConnection connection, ChatWithLastMessage chat, CancellationToken cancellationToken)
    {
        if (chat.LastMessage is not { SentAtMs: { } newestTime } newest)
        {
            return;
        }

        if (!_lastMessageByChat.TryGetValue(chat.Id, out var last))
        {
            if (newestTime < _startedAtMs)
            {
                _lastMessageByChat[chat.Id] = new LastMessage(newest.Id, newestTime); // с запуска моста в чате ничего не писали
                return;
            }

            last = new LastMessage(0, _startedAtMs);
        }

        try
        {
            while (newest.Id > last.Id)
            {
                var history = await GetHistoryAsync(connection, new ChatHistoryRequest(chat.Id, last.SentAtMs, Forward: HistoryPageSize, Backward: 0), cancellationToken);
                var missed = history.Where(message => message.Id > last.Id).OrderBy(message => message.Id).ToList();
                if (missed.Count == 0)
                {
                    return;
                }

                foreach (var message in missed.Where(message => message.Status != MaxMessage.Removed))
                {
                    PublishAsNew(message);
                }

                last = new LastMessage(missed[^1].Id, missed[^1].SentAtMs ?? last.SentAtMs);
            }
        }
        catch (Exception ex) when (ex is MaxApiException or TimeoutException)
        {
            logger.LogWarning("Не удалось загрузить историю чата {ChatId}, беру только последнее сообщение: {Problem}", chat.Id, ex.Message);
            PublishAsNew(newest with { ChatId = chat.Id });
        }
    }

    private static async Task<List<MaxMessage>> GetHistoryAsync(MaxConnection connection, ChatHistoryRequest request, CancellationToken cancellationToken)
    {
        var response = await connection.RequestAsync<ChatHistoryResponse>(MaxOpcode.GetChatHistory, request, cancellationToken);
        return (response.Messages ?? []).Select(message => message with { ChatId = request.ChatId }).ToList();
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

    // Пропущенное сообщение для нас новое, даже если его уже успели исправить.
    private void PublishAsNew(MaxMessage message) => Publish(message with { Status = null });

    private void Publish(MaxMessage message)
    {
        lock (_lock)
        {
            var isNew = message.Status is null;
            if (isNew && _lastMessageByChat.TryGetValue(message.ChatId, out var last) && message.Id <= last.Id)
            {
                return; // уже было
            }

            if (isNew)
            {
                _lastMessageByChat[message.ChatId] = new LastMessage(message.Id, message.SentAtMs ?? 0);
            }

            _queue.Writer.TryWrite(converter.Convert(message));
        }
    }
}
