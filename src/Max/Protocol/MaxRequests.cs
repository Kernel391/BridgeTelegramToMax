using System.Text.Json.Serialization;

namespace BridgeTelegramToMax.Max.Protocol;

internal sealed record HandshakeRequest(string DeviceId, BrowserInfo UserAgent);

internal sealed record BrowserInfo(
    string DeviceType,
    string PushDeviceType,
    string Locale,
    string DeviceLocale,
    string OsVersion,
    string DeviceName,
    string HeaderUserAgent,
    bool IsPwa,
    string AppVersion,
    string Screen,
    string Timezone);

internal sealed record LoginRequest(
    string Token,
    int ChatsCount,
    bool Interactive,
    int ChatsSync,
    int ContactsSync,
    int PresenceSync,
    int DraftsSync);

internal sealed record PingRequest(bool Interactive);

internal sealed record ChatsRequest(long[] ChatIds);

internal sealed record ContactsRequest(long[] ContactIds);

/// <summary>
/// Просит Forward сообщений после момента From (включительно) или Backward сообщений до него. From в миллисекундах.
/// </summary>
internal sealed record ChatHistoryRequest(long ChatId, long From, int Forward, int Backward, bool GetMessages = true);

internal sealed record VideoLinksRequest(long ChatId, long MessageId, string? Token, long? VideoId);

internal sealed record FileLinkRequest(long ChatId, long MessageId, long? FileId);

/// <param name="Count">Сколько файлов собираемся загрузить.</param>
internal sealed record UploadUrlRequest(int Count);

internal sealed record MessageReceivedConfirmation(long ChatId, long MessageId);

internal sealed record SendMessageRequest(long ChatId, MessageToSend Message, bool Notify);

internal sealed record MessageToSend(
    [property: JsonPropertyName("cid")] long ClientMessageId,
    string Text,
    object[] Elements,
    object[] Attaches,
    [property: JsonPropertyName("link")] ReplyToSend? Reply);

internal sealed record ReplyToSend(long MessageId)
{
    public string Type => MaxQuote.Reply;
}

internal sealed record PhotoToSend(string PhotoToken)
{
    [JsonPropertyName("_type")]
    public string Type => MaxAttachment.Photo;
}

internal sealed record FileToSend(long FileId)
{
    [JsonPropertyName("_type")]
    public string Type => MaxAttachment.File;
}
