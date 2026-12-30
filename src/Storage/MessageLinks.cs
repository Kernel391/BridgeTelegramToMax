namespace BridgeTelegramToMax.Storage;

/// <summary>
/// Помнит, какое сообщение мессенджера стало каким сообщением Telegram. Нужно для ответов, правок и удалений, а также
/// чтобы не пересылать одно сообщение дважды. Последние 100 пар хранятся в файле messages.json.
/// </summary>
public sealed class MessageLinks
{
    private const int LinksInMemory = 20_000;
    private const int LinksInFile = 100;

    private sealed record Link(long ChatId, long MessageId, int TelegramMessageId);

    private readonly string _file;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private readonly List<Link> _links; // от старых к новым

    public MessageLinks(string folder, ILogger logger)
    {
        _file = Path.Combine(folder, "messages.json");
        _logger = logger;
        _links = JsonFile.Load<List<Link>>(_file, logger);
    }

    public void Add(long chatId, long messageId, int telegramMessageId)
    {
        lock (_lock)
        {
            _links.Add(new Link(chatId, messageId, telegramMessageId));
            if (_links.Count > LinksInMemory)
            {
                _links.RemoveAt(0);
            }

            JsonFile.Save(_file, _links.TakeLast(LinksInFile), _logger);
        }
    }

    /// <summary>
    /// Одно сообщение мессенджера может занять несколько сообщений Telegram. Возвращает первое: в нём текст.
    /// </summary>
    public int? FindTelegramMessage(long chatId, long messageId)
    {
        lock (_lock)
        {
            return _links.Find(link => link.ChatId == chatId && link.MessageId == messageId)?.TelegramMessageId;
        }
    }

    public long? FindMessengerMessage(int telegramMessageId)
    {
        lock (_lock)
        {
            return _links.FindLast(link => link.TelegramMessageId == telegramMessageId)?.MessageId;
        }
    }
}
