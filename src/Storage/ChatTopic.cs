namespace BridgeTelegramToMax.Storage;

/// <summary>
/// Тема Telegram, в которую пересылается чат мессенджера.
/// </summary>
public sealed class ChatTopic
{
    public int TopicId { get; set; }

    /// <summary>
    /// Название чата ещё неизвестно, тема называется «Чат 123».
    /// </summary>
    public bool HasTemporaryTitle { get; set; }

    /// <summary>
    /// ID последнего сообщения чата, которое уже есть в теме.
    /// </summary>
    public long LastMessageId { get; set; }
}
