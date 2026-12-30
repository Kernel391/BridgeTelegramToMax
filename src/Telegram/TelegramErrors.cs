using Telegram.Bot.Exceptions;

namespace BridgeTelegramToMax.Telegram;

/// <summary>
/// Узнаёт ошибки Telegram. Отдельных кодов у них нет, поэтому приходится смотреть на текст.
/// </summary>
public static class TelegramErrors
{
    /// <summary>
    /// Тему удалили.
    /// </summary>
    public static bool IsTopicMissing(this Exception exception) => exception.IsBadRequest("thread not found");

    /// <summary>
    /// Сообщение, на которое мы отвечаем, удалили.
    /// </summary>
    public static bool IsReplyTargetMissing(this Exception exception)
        => exception.IsBadRequest("replied not found") || exception.IsBadRequest("reply message not found");

    /// <summary>
    /// У сообщения нет текста, есть только вложение.
    /// </summary>
    public static bool HasNoText(this Exception exception) => exception.IsBadRequest("no text in the message");

    /// <summary>
    /// Новый текст сообщения не отличается от старого.
    /// </summary>
    public static bool IsNotModified(this Exception exception) => exception.IsBadRequest("not modified");

    /// <summary>
    /// Telegram не принял само содержимое. Тема и сообщение для ответа при этом на месте.
    /// </summary>
    public static bool IsContentRejected(this Exception exception)
        => exception.IsBadRequest("") && !exception.IsTopicMissing() && !exception.IsReplyTargetMissing();

    private static bool IsBadRequest(this Exception exception, string text)
        => exception is ApiRequestException { ErrorCode: 400 } && exception.Message.Contains(text, StringComparison.OrdinalIgnoreCase);
}
