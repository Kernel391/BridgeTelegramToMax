using System.Text.Json.Serialization;

namespace BridgeTelegramToMax.Max.Protocol;

/// <summary>
/// Сообщение в том виде, в каком его присылает MAX.
/// </summary>
internal sealed record MaxMessage
{
    public const string Edited = "EDITED";
    public const string Removed = "REMOVED";

    public long Id { get; init; }

    /// <summary>
    /// MAX присылает ID чата рядом с сообщением, а не внутри, поэтому его проставляет клиент.
    /// </summary>
    [JsonIgnore]
    public long ChatId { get; init; }

    [JsonPropertyName("sender")]
    public long? SenderId { get; init; }

    public string? Text { get; init; }

    /// <summary>
    /// <see cref="Edited"/>, <see cref="Removed"/> или null у нового сообщения.
    /// </summary>
    public string? Status { get; init; }

    /// <summary>
    /// Время отправки в миллисекундах.
    /// </summary>
    [JsonPropertyName("time")]
    public long? SentAtMs { get; init; }

    /// <summary>
    /// ID, который придумал отправитель. По нему мост узнаёт свои сообщения.
    /// </summary>
    [JsonPropertyName("cid")]
    public long? ClientMessageId { get; init; }

    [JsonPropertyName("attaches")]
    public List<MaxAttachment>? Attachments { get; init; }

    [JsonPropertyName("link")]
    public MaxQuote? Quote { get; init; }
}

/// <summary>
/// Ответ на сообщение или пересылка.
/// </summary>
internal sealed record MaxQuote(string? Type, MaxMessage? Message, string? ChatName, long? ChatId)
{
    public const string Reply = "REPLY";
    public const string Forward = "FORWARD";
}

internal sealed record MaxAttachment
{
    public const string Photo = "PHOTO";
    public const string Video = "VIDEO";
    public const string Audio = "AUDIO";
    public const string File = "FILE";
    public const string Contact = "CONTACT";
    public const string Sticker = "STICKER";

    [JsonPropertyName("_type")]
    public string? Type { get; init; }

    /// <summary>
    /// Имя файла или контакта.
    /// </summary>
    public string? Name { get; init; }

    public long? Size { get; init; }

    /// <summary>
    /// Ссылка на фото.
    /// </summary>
    public string? BaseUrl { get; init; }

    /// <summary>
    /// Ссылка на голосовое.
    /// </summary>
    public string? Url { get; init; }

    public long? FileId { get; init; }

    public long? VideoId { get; init; }

    /// <summary>
    /// Нужен, чтобы запросить ссылку на видео.
    /// </summary>
    public string? Token { get; init; }

    /// <summary>
    /// 1 у «кружка». Это предположение: на настоящем кружке не проверено.
    /// </summary>
    public int? VideoType { get; init; }

    [JsonPropertyName("duration")]
    public long? DurationMs { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    [JsonConverter(typeof(NumberOrStringConverter))]
    public string? Phone { get; init; }

    /// <summary>
    /// Визитка контакта в формате vCard.
    /// </summary>
    [JsonPropertyName("vcfBody")]
    public string? Vcard { get; init; }
}
