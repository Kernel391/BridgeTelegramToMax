using BridgeTelegramToMax.Max.Protocol;
using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Max;

/// <summary>
/// Переводит сообщения MAX в общий для всех мессенджеров вид.
/// </summary>
internal sealed class MaxMessageConverter(MaxClient client)
{
    public ChatMessage Convert(MaxMessage message) => new()
    {
        Id = message.Id,
        ChatId = message.ChatId,
        Status = message.Status switch
        {
            null => ChatMessageStatus.New,
            MaxMessage.Edited => ChatMessageStatus.Edited,
            MaxMessage.Removed => ChatMessageStatus.Removed,
            _ => ChatMessageStatus.Unknown,
        },
        SenderId = message.SenderId,
        SentAt = DateTimeOffset.FromUnixTimeMilliseconds(message.SentAtMs ?? 0),
        IsSentByBridge = client.IsSentByBridge(message),
        Text = message.Text ?? "",
        Attachments = (message.Attachments ?? []).Select(attachment => ConvertAttachment(message, attachment)).ToList(),
        Quotes = ConvertQuote(message) is { } quote ? [quote] : [],
    };

    private ChatQuote? ConvertQuote(MaxMessage message)
    {
        if (message.Quote is not { Message: { Id: > 0 } quoted } quote)
        {
            return null;
        }

        // У ответа чата в цитате нет: цитируемое сообщение из того же чата. Цитата внутри цитаты нам не нужна.
        var quotedChatId = quote.ChatId is null or 0 ? message.ChatId : quote.ChatId.Value;
        return new ChatQuote(
            quote.Type == MaxQuote.Forward ? ChatQuoteKind.Forward : ChatQuoteKind.Reply,
            Convert(quoted with { ChatId = quotedChatId, Quote = null }),
            quote.ChatName);
    }

    private ChatAttachment ConvertAttachment(MaxMessage message, MaxAttachment attachment) => new()
    {
        Kind = attachment.Type switch
        {
            MaxAttachment.Photo => ChatAttachmentKind.Photo,
            MaxAttachment.Video when attachment.VideoType == 1 => ChatAttachmentKind.RoundVideo,
            MaxAttachment.Video => ChatAttachmentKind.Video,
            MaxAttachment.Audio => ChatAttachmentKind.Voice,
            MaxAttachment.File => ChatAttachmentKind.File,
            MaxAttachment.Contact => ChatAttachmentKind.Contact,
            MaxAttachment.Sticker => ChatAttachmentKind.NameOnly,
            _ => ChatAttachmentKind.Other,
        },
        Name = attachment.Type == MaxAttachment.Sticker ? "Стикер" : attachment.Name,
        Size = attachment.Size,
        Duration = attachment.DurationMs is { } milliseconds ? TimeSpan.FromMilliseconds(milliseconds) : null,
        Width = attachment.Width,
        Height = attachment.Height,
        Phone = attachment.Phone,
        Vcard = attachment.Vcard,
        GetUrlAsync = cancellationToken => attachment.Type switch
        {
            MaxAttachment.Video => client.GetVideoUrlAsync(message, attachment, cancellationToken),
            MaxAttachment.File => client.GetFileUrlAsync(message, attachment, cancellationToken),
            _ => Task.FromResult(attachment.BaseUrl ?? attachment.Url),
        },
    };
}
