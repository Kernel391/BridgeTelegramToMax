using System.Text.Json;
using System.Text.Json.Serialization;

namespace BridgeTelegramToMax.Vk.Protocol;

/// <summary>
/// Сообщение в том виде, в каком его присылает ВК.
/// </summary>
internal sealed record VkMessage
{
    /// <summary>
    /// Номер сообщения в чате: 1, 2, 3... Именно по нему мост различает сообщения.
    /// </summary>
    [JsonPropertyName("conversation_message_id")]
    public long NumberInChat { get; init; }

    /// <summary>
    /// ID чата. У личного чата совпадает с ID собеседника, у сообщества отрицательный, у беседы больше 2000000000.
    /// </summary>
    [JsonPropertyName("peer_id")]
    public long ChatId { get; init; }

    [JsonPropertyName("from_id")]
    public long SenderId { get; init; }

    /// <summary>
    /// Время отправки в секундах.
    /// </summary>
    public long Date { get; init; }

    /// <summary>
    /// Время последней правки в секундах. У сообщения, которое не правили, его нет.
    /// </summary>
    public long? UpdateTime { get; init; }

    public string? Text { get; init; }

    /// <summary>
    /// Случайное число, которое придумал отправитель. По нему мост узнаёт свои сообщения.
    /// </summary>
    public long? RandomId { get; init; }

    public List<VkAttachment>? Attachments { get; init; }

    public VkMessage? ReplyMessage { get; init; }

    [JsonPropertyName("fwd_messages")]
    public List<VkMessage>? ForwardedMessages { get; init; }

    public VkPlace? Geo { get; init; }

    /// <summary>
    /// Есть только у служебных сообщений: кто-то вошёл в беседу, сменил её название и так далее.
    /// </summary>
    public JsonElement? Action { get; init; }
}

internal sealed record VkPlace(VkCoordinates? Coordinates);

internal sealed record VkCoordinates(double Latitude, double Longitude);

/// <summary>
/// Вложение. Заполнено то поле, название которого указано в Type.
/// </summary>
internal sealed record VkAttachment
{
    public string Type { get; init; } = "";

    public VkPhoto? Photo { get; init; }

    public VkVideo? Video { get; init; }

    public VkVideo? VideoMessage { get; init; }

    public VkVoice? AudioMessage { get; init; }

    public VkDocument? Doc { get; init; }

    public VkGraffiti? Graffiti { get; init; }

    public VkSong? Audio { get; init; }

    public VkPost? Wall { get; init; }

    public VkLink? Link { get; init; }

    public VkSticker? Sticker { get; init; }
}

internal sealed record VkPhoto(List<VkPhotoSize>? Sizes, VkPhotoSize? OrigPhoto);

internal sealed record VkPhotoSize(string? Url, int Width, int Height);

/// <param name="Files">Ссылки по качеству, см. <see cref="Messengers.VideoLinks"/>. ВК присылает их не всегда.</param>
/// <param name="LinkMp4">Ссылка на «кружок».</param>
internal sealed record VkVideo(
    long OwnerId,
    long Id,
    string? AccessKey,
    int? Duration,
    int? Width,
    int? Height,
    Dictionary<string, JsonElement>? Files,
    string? LinkMp4);

internal sealed record VkVoice(string? LinkOgg, string? LinkMp3, int? Duration);

/// <param name="Ext">Расширение файла без точки.</param>
internal sealed record VkDocument(string? Title, string? Ext, long? Size, string? Url);

internal sealed record VkGraffiti(string? Url);

internal sealed record VkSong(string? Artist, string? Title);

internal sealed record VkPost(long Id, long? OwnerId, long? ToId, long? FromId);

internal sealed record VkLink(string? Url, string? Title);

/// <param name="Images">Картинка с прозрачным фоном в разных размерах.</param>
/// <param name="ImagesWithBackground">То же с обычным фоном.</param>
internal sealed record VkSticker(List<VkPhotoSize>? Images, List<VkPhotoSize>? ImagesWithBackground);
