namespace BridgeTelegramToMax.Max.Protocol;

/// <summary>
/// Ответ на вход: профиль владельца и недавние чаты с последним сообщением каждого.
/// </summary>
internal sealed record LoginResponse(MaxProfile? Profile, List<ChatWithLastMessage>? Chats);

internal sealed record MaxProfile(MaxProfileContact? Contact, long? Id);

internal sealed record MaxProfileContact(long? Id);

internal sealed record ChatWithLastMessage(long Id, MaxMessage? LastMessage);

internal sealed record ChatsResponse(List<MaxChat>? Chats);

/// <param name="Type">DIALOG (личный чат, у него нет названия), CHAT или CHANNEL.</param>
internal sealed record MaxChat(long Id, string? Type, string? Title);

internal sealed record ContactsResponse(List<MaxContact>? Contacts);

internal sealed record MaxContact(List<MaxContactName>? Names);

internal sealed record MaxContactName(string? Name);

internal sealed record ChatHistoryResponse(List<MaxMessage>? Messages);

internal sealed record SendMessageResponse(MaxMessage? Message);

internal sealed record FileLinkResponse(string? Url);

internal sealed record PhotoUploadUrlResponse(string? Url);

/// <summary>
/// Ответ сервера загрузки: {"photos": {"ключ": {"token": "..."}}}.
/// </summary>
internal sealed record PhotoUploadedResponse(Dictionary<string, UploadedPhoto>? Photos);

internal sealed record UploadedPhoto(string? Token);

internal sealed record FileUploadUrlResponse(List<FileUploadUrl>? Info);

internal sealed record FileUploadUrl(string? Url, long FileId);

internal sealed record MessageNotification(long ChatId, MaxMessage? Message);

internal sealed record FileReadyNotification(long FileId);
