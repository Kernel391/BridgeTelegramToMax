namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// Сообщение мессенджера.
/// </summary>
public sealed record ChatMessage
{
    /// <summary>
    /// ID сообщения. В одном чате у более нового сообщения ID всегда больше.
    /// </summary>
    public required long Id { get; init; }

    public required long ChatId { get; init; }

    public ChatMessageStatus Status { get; init; }

    public long? SenderId { get; init; }

    public DateTimeOffset SentAt { get; init; }

    /// <summary>
    /// Сообщение отправил сам мост.
    /// </summary>
    public bool IsSentByBridge { get; init; }

    /// <summary>
    /// Служебное сообщение: кто-то вошёл в чат, сменил его название. Такие не пересылаются.
    /// </summary>
    public bool IsService { get; init; }

    public string Text { get; init; } = "";

    public IReadOnlyList<ChatAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// На какое сообщение это отвечает и какие пересылает.
    /// </summary>
    public IReadOnlyList<ChatQuote> Quotes { get; init; } = [];
}

public enum ChatMessageStatus
{
    New,
    Edited,
    Removed,
    Unknown,
}

/// <param name="ChatName">Из какого чата переслано, если известно.</param>
public sealed record ChatQuote(ChatQuoteKind Kind, ChatMessage Message, string? ChatName);

public enum ChatQuoteKind
{
    Reply,
    Forward,
}
