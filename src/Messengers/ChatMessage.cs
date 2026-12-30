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

    /// <summary>
    /// Сообщение написал владелец аккаунта.
    /// </summary>
    public bool IsOwn { get; init; }

    /// <summary>
    /// Сообщение отправил сам мост.
    /// </summary>
    public bool IsSentByBridge { get; init; }

    public string Text { get; init; } = "";

    public IReadOnlyList<ChatAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// На какое сообщение это отвечает или какое пересылает.
    /// </summary>
    public ChatQuote? Quote { get; init; }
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

/// <param name="IsDirect">Личный чат с одним собеседником.</param>
public sealed record ChatInfo(long Id, string? Title, bool IsDirect);
