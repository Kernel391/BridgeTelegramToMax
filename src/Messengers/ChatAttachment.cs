namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// Вложение сообщения. Заполнено только то, что есть у вложения этого вида.
/// </summary>
public sealed record ChatAttachment
{
    public required ChatAttachmentKind Kind { get; init; }

    /// <summary>
    /// Имя файла или контакта, у фото необязательное название («Стикер»), а у <see cref="ChatAttachmentKind.NameOnly"/> то, что показать вместо вложения.
    /// </summary>
    public string? Name { get; init; }

    public long? Size { get; init; }

    public TimeSpan? Duration { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public string? Phone { get; init; }

    public string? Vcard { get; init; }

    /// <summary>
    /// Страница, на которой вложение можно посмотреть в самом мессенджере.
    /// </summary>
    public string? WebPage { get; init; }

    /// <summary>
    /// Узнаёт ссылку на файл. Это функция, потому что некоторые ссылки мессенджер выдаёт только по запросу.
    /// </summary>
    public Func<CancellationToken, Task<string?>> GetUrlAsync { get; init; } = _ => Task.FromResult<string?>(null);

    /// <summary>
    /// Название вложения для людей или null, если показывать его незачем.
    /// </summary>
    public string? Label => Kind switch
    {
        ChatAttachmentKind.Photo => Name ?? "Фото",
        ChatAttachmentKind.Video => "Видео",
        ChatAttachmentKind.RoundVideo => "Кружок",
        ChatAttachmentKind.Voice => "Голосовое",
        ChatAttachmentKind.File => $"Файл {Name}".TrimEnd(),
        ChatAttachmentKind.Contact => $"Контакт {Name}".TrimEnd(),
        ChatAttachmentKind.NameOnly => Name,
        _ => null,
    };
}

public enum ChatAttachmentKind
{
    Photo,
    Video,
    RoundVideo,
    Voice,
    File,
    Contact,

    /// <summary>
    /// То, что нельзя переслать: стикер, запись, опрос. В Telegram приходит название и, если есть, ссылка.
    /// </summary>
    NameOnly,

    /// <summary>
    /// То, что в Telegram не нужно: кнопки, превью ссылок.
    /// </summary>
    Other,
}

/// <summary>
/// Фото или файл, который нужно отправить в мессенджер.
/// </summary>
public sealed record OutgoingAttachment(byte[] Content, string FileName, string ContentType, bool IsPhoto);
