namespace BridgeTelegramToMax.Storage;

/// <summary>
/// Помнит, какому чату мессенджера соответствует какая тема Telegram. Хранится в файле topics.json: узнать список тем
/// у Telegram бот не может.
/// </summary>
public sealed class TopicStore
{
    private readonly string _file;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private readonly Dictionary<long, ChatTopic> _topicByChat;

    public TopicStore(string folder, ILogger logger)
    {
        _file = Path.Combine(folder, "topics.json");
        _logger = logger;
        _topicByChat = JsonFile.Load<Dictionary<long, ChatTopic>>(_file, logger);
    }

    public ChatTopic? FindTopic(long chatId)
    {
        lock (_lock)
        {
            return _topicByChat.GetValueOrDefault(chatId);
        }
    }

    public long? FindChat(int topicId)
    {
        lock (_lock)
        {
            foreach (var (chatId, topic) in _topicByChat)
            {
                if (topic.TopicId == topicId)
                {
                    return chatId;
                }
            }

            return null;
        }
    }

    public void Save(long chatId, ChatTopic topic)
    {
        lock (_lock)
        {
            _topicByChat[chatId] = topic;
            JsonFile.Save(_file, _topicByChat, _logger);
        }
    }
}
