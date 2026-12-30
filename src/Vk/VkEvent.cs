namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Что произошло в чатах ВК. Самого сообщения в событии нет, его нужно запросить.
/// </summary>
internal abstract record VkEvent;

/// <param name="MessageId">Общий ID сообщения во всём аккаунте, а не номер в чате.</param>
internal sealed record MessageArrived(long MessageId) : VkEvent;

internal sealed record MessageEdited(long ChatId, long NumberInChat) : VkEvent;

internal sealed record MessageRemoved(long ChatId, long NumberInChat) : VkEvent;
