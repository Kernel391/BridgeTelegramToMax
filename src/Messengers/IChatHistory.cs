namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// История чатов мессенджера. Из неё <see cref="IncomingMessages"/> догружает пропущенное.
/// </summary>
public interface IChatHistory
{
    /// <summary>
    /// Возвращает последние сообщения чата.
    /// </summary>
    Task<List<ChatMessage>> GetLastMessagesAsync(long chatId, int count, CancellationToken cancellationToken);

    /// <summary>
    /// Возвращает сообщения, которые пришли в чат после <paramref name="last"/>. Если их много, можно вернуть только
    /// самые ранние: остальные запросят ещё раз. Лишние сообщения не мешают.
    /// </summary>
    Task<List<ChatMessage>> GetMessagesAfterAsync(long chatId, MessagePosition last, CancellationToken cancellationToken);
}

/// <summary>
/// Место сообщения в чате.
/// </summary>
public sealed record MessagePosition(long MessageId, DateTimeOffset SentAt);
