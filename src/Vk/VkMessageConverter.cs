using System.Text.RegularExpressions;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Vk.Protocol;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Переводит сообщения ВК в общий для всех мессенджеров вид.
/// </summary>
internal sealed partial class VkMessageConverter(VkClient client, string siteUrl)
{
    // Как назвать вложения, которые нельзя переслать.
    private static readonly Dictionary<string, string> AttachmentNames = new()
    {
        ["wall_reply"] = "Комментарий",
        ["poll"] = "Опрос",
        ["market"] = "Товар",
        ["gift"] = "Подарок",
        ["story"] = "История",
        ["article"] = "Статья",
        ["call"] = "Звонок",
    };

    public ChatMessage Convert(VkMessage message) => new()
    {
        Id = message.NumberInChat,
        ChatId = message.ChatId,
        SenderId = message.SenderId,
        SentAt = DateTimeOffset.FromUnixTimeSeconds(message.Date),
        IsSentByBridge = client.IsSentByBridge(message),
        IsService = message.Action is not null,
        Text = MentionRegex().Replace(message.Text ?? "", "$1"),
        Attachments = ConvertAttachments(message),
        Quotes = ConvertQuotes(message),
    };

    // Упоминание выглядит так: «[id1|Павел]». Оставляем только имя.
    [GeneratedRegex(@"\[(?:id|club|public)\d+\|([^\]]+)\]")]
    private static partial Regex MentionRegex();

    private List<ChatQuote> ConvertQuotes(VkMessage message)
    {
        var quotes = new List<ChatQuote>();
        if (message.ReplyMessage is not null)
        {
            quotes.Add(new ChatQuote(ChatQuoteKind.Reply, ConvertQuoted(message.ReplyMessage), ChatName: null));
        }

        foreach (var forwarded in message.ForwardedMessages ?? [])
        {
            quotes.Add(new ChatQuote(ChatQuoteKind.Forward, ConvertQuoted(forwarded), ChatName: null));
        }

        return quotes;
    }

    // Цитаты внутри цитат нам не нужны.
    private ChatMessage ConvertQuoted(VkMessage message) => Convert(message with { ReplyMessage = null, ForwardedMessages = null });

    private List<ChatAttachment> ConvertAttachments(VkMessage message)
    {
        var attachments = (message.Attachments ?? []).Select(attachment => ConvertAttachment(attachment, message.Text ?? "")).ToList();
        if (message.Geo?.Coordinates is { } place)
        {
            attachments.Add(NameOnly("Место на карте", FormattableString.Invariant($"https://yandex.ru/maps/?pt={place.Longitude},{place.Latitude}&z=16")));
        }

        return attachments;
    }

    private ChatAttachment ConvertAttachment(VkAttachment attachment, string messageText) => attachment switch
    {
        { Photo: { } photo } => File(ChatAttachmentKind.Photo, FindLargest(photo)?.Url),
        { Graffiti: { } graffiti } => File(ChatAttachmentKind.Photo, graffiti.Url),
        { AudioMessage: { } voice } => File(ChatAttachmentKind.Voice, voice.LinkOgg ?? voice.LinkMp3) with { Duration = Seconds(voice.Duration) },
        { VideoMessage: { } video } => Video(ChatAttachmentKind.RoundVideo, video),
        { Video: { } video } => Video(ChatAttachmentKind.Video, video) with { WebPage = $"{siteUrl}/video{video.OwnerId}_{video.Id}" },
        { Doc: { } document } => File(ChatAttachmentKind.File, document.Url) with { Name = FileNameOf(document), Size = document.Size },
        { Audio: { } song } => NameOnly($"Песня {song.Artist} — {song.Title}"),
        { Wall: { } post } => NameOnly("Запись на стене", $"{siteUrl}/wall{post.OwnerId ?? post.ToId ?? post.FromId}_{post.Id}"),

        // Обычно ссылка уже есть в тексте, тогда повторять её незачем.
        { Link: { Url: { } url } } when messageText.Contains(url) => new ChatAttachment { Kind = ChatAttachmentKind.Other },
        { Link: { Url: { } url } link } => NameOnly(string.IsNullOrWhiteSpace(link.Title) ? url : link.Title, url),

        // Берём картинку с фоном: фотография в Telegram прозрачной не бывает.
        { Sticker: { } sticker } => File(ChatAttachmentKind.Photo, (FindLargest(sticker.ImagesWithBackground) ?? FindLargest(sticker.Images))?.Url) with { Name = "Стикер" },
        _ => NameOnly(AttachmentNames.GetValueOrDefault(attachment.Type, "Вложение, которое видно только в ВК")),
    };

    private static ChatAttachment File(ChatAttachmentKind kind, string? url)
        => new() { Kind = kind, GetUrlAsync = _ => Task.FromResult(string.IsNullOrEmpty(url) ? null : url) };

    private static ChatAttachment NameOnly(string name, string? url = null) => new() { Kind = ChatAttachmentKind.NameOnly, Name = name, WebPage = url };

    private ChatAttachment Video(ChatAttachmentKind kind, VkVideo video) => new()
    {
        Kind = kind,
        Duration = Seconds(video.Duration),
        Width = video.Width,
        Height = video.Height,
        GetUrlAsync = cancellationToken => client.GetVideoUrlAsync(video, cancellationToken),
    };

    private static VkPhotoSize? FindLargest(VkPhoto photo)
        => photo.OrigPhoto?.Url is not null ? photo.OrigPhoto : FindLargest(photo.Sizes);

    private static VkPhotoSize? FindLargest(List<VkPhotoSize>? sizes) => sizes?.MaxBy(size => size.Width * size.Height);

    // В названии документа расширения может не быть, хотя ВК его знает.
    private static string FileNameOf(VkDocument document)
    {
        var name = string.IsNullOrWhiteSpace(document.Title) ? "file" : document.Title;
        var extension = string.IsNullOrEmpty(document.Ext) ? "" : "." + document.Ext;
        return name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name : name + extension;
    }

    private static TimeSpan? Seconds(int? seconds) => seconds is { } value ? TimeSpan.FromSeconds(value) : null;
}
