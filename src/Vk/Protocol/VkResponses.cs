using System.Text.Json;
using System.Text.Json.Serialization;

namespace BridgeTelegramToMax.Vk.Protocol;

/// <summary>
/// Любой ответ API: либо Response, либо Error.
/// </summary>
internal sealed record VkAnswer<T>(T? Response, VkError? Error);

internal sealed record VkError(int ErrorCode, string? ErrorMsg);

/// <summary>
/// Ответ на запрос токена. Type равен okay, если ВК узнал пользователя по cookie.
/// </summary>
internal sealed record TokenAnswer(string? Type, JsonElement Data);

/// <param name="Expires">Когда токен перестанет действовать, в секундах.</param>
internal sealed record VkToken(string AccessToken, long Expires, long UserId);

internal sealed record VkItems<T>(List<T>? Items);

internal sealed record VkConversation(VkMessage? LastMessage);

internal sealed record VkConversationInfo(VkChatSettings? ChatSettings);

internal sealed record VkChatSettings(string? Title);

internal sealed record VkUser(string? FirstName, string? LastName);

internal sealed record VkGroups(List<VkGroup>? Groups);

internal sealed record VkGroup(string? Name);

internal sealed record VkSentMessage([property: JsonPropertyName("cmid")] long NumberInChat);

internal sealed record VkUploadUrl(string? UploadUrl);

internal sealed record VkUploadedPhoto(JsonElement Server, string? Photo, string? Hash);

internal sealed record VkUploadedDocument(string? File, string? Error);

internal sealed record VkSavedDocument(VkFileId? Doc);

/// <summary>
/// Обозначение фото, файла или видео в ВК, например 1_2_ключ.
/// </summary>
internal sealed record VkFileId(long OwnerId, long Id, string? AccessKey)
{
    public override string ToString() => AccessKey is null ? $"{OwnerId}_{Id}" : $"{OwnerId}_{Id}_{AccessKey}";
}

/// <summary>
/// Адрес сервера Long Poll. Ts: номер последнего полученного события.
/// </summary>
internal sealed record LongPollServer(string Server, string Key, long Ts);

/// <param name="Failed">Не null, если адрес сервера устарел и нужно взять новый.</param>
/// <param name="Updates">События. Каждое это массив: первым идёт код события, дальше его данные.</param>
internal sealed record LongPollAnswer(long Ts, int? Failed, List<List<JsonElement>>? Updates);
