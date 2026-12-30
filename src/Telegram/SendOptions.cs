using Telegram.Bot.Types;

namespace BridgeTelegramToMax.Telegram;

/// <summary>
/// Куда и как отправить сообщение.
/// </summary>
/// <param name="TopicId">Тема группы, null для General.</param>
/// <param name="ReplyTo">ID сообщения Telegram, на которое ответить.</param>
/// <param name="Caption">Подпись к вложению в HTML.</param>
/// <param name="IsSilent">Доставить без звука.</param>
public sealed record SendOptions(int? TopicId = null, int? ReplyTo = null, string? Caption = null, bool IsSilent = false)
{
    public ReplyParameters? Reply => ReplyTo is { } messageId ? new ReplyParameters { MessageId = messageId } : null;

    /// <summary>
    /// Если сообщение приходится делить на части, ответ и подпись достаются только первой. Это настройки для остальных.
    /// </summary>
    public SendOptions ForNextPart() => new(TopicId, IsSilent: IsSilent);
}
