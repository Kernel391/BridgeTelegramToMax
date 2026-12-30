using System.Text;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Telegram;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Пересылает вложения в Telegram в том же виде: фото остаётся фото, голосовое голосовым, «кружок» кружком.
/// Ни одно вложение не теряется: если переслать файл не вышло, вместо него приходит ссылка или причина.
/// </summary>
public sealed class AttachmentsToTelegram(TelegramGroup group, IMessengerClient client, int maxMegabytes, ILogger logger)
{
    private const int MaxAlbumSize = 10;
    private const int MaxVcardBytes = 2048;
    private const double BytesInMegabyte = 1024 * 1024;

    /// <summary>
    /// Скачанное вложение. Вместо файла может быть объяснение, почему его нет (HTML). У контакта нет ни того, ни другого.
    /// </summary>
    private sealed record Download(ChatAttachment Attachment, TemporaryFile? File = null, string? Problem = null);

    public static bool CanSend(ChatAttachment attachment)
        => attachment.Kind is not (ChatAttachmentKind.NameOnly or ChatAttachmentKind.Other);

    public static bool CanHaveCaption(ChatAttachment attachment)
        => attachment.Kind is not (ChatAttachmentKind.RoundVideo or ChatAttachmentKind.Contact);

    /// <summary>
    /// Отправляет вложения по порядку и возвращает отправленные сообщения. Подпись и ответ достаются первому из них.
    /// </summary>
    public async Task<List<Message>> SendAsync(IReadOnlyList<ChatAttachment> attachments, SendOptions options, CancellationToken cancellationToken)
    {
        var sentMessages = new List<Message>();
        foreach (var album in SplitIntoAlbums(attachments))
        {
            var downloads = new List<Download>();
            try
            {
                foreach (var attachment in album)
                {
                    downloads.Add(await DownloadAsync(attachment, cancellationToken));
                }

                var albumMessages = await TrySendAlbumAsync(downloads, options, cancellationToken);
                if (albumMessages.Length > 0)
                {
                    sentMessages.AddRange(albumMessages);
                    options = options.ForNextPart();
                }

                // По одному отправляем то, что не вошло в альбом.
                foreach (var download in downloads.Where(download => albumMessages.Length == 0 || download.File is null))
                {
                    sentMessages.Add(await SendOneAsync(download, options, cancellationToken));
                    options = options.ForNextPart();
                }
            }
            finally
            {
                downloads.ForEach(download => download.File?.Dispose());
            }
        }

        return sentMessages;
    }

    // В один альбом можно собрать идущие подряд фото и видео или идущие подряд файлы. Остальное отправляется отдельно.
    private static List<List<ChatAttachment>> SplitIntoAlbums(IReadOnlyList<ChatAttachment> attachments)
    {
        var albums = new List<List<ChatAttachment>>();
        foreach (var attachment in attachments)
        {
            if (albums.LastOrDefault() is { } album && album.Count < MaxAlbumSize && CanShareAlbum(album[^1], attachment))
            {
                album.Add(attachment);
            }
            else
            {
                albums.Add([attachment]);
            }
        }

        return albums;
    }

    private static bool CanShareAlbum(ChatAttachment first, ChatAttachment second)
        => (IsPhotoOrVideo(first) && IsPhotoOrVideo(second))
           || (first.Kind == ChatAttachmentKind.File && second.Kind == ChatAttachmentKind.File);

    private static bool IsPhotoOrVideo(ChatAttachment attachment)
        => attachment.Kind is ChatAttachmentKind.Photo or ChatAttachmentKind.Video;

    // ---------- Скачивание ----------

    private async Task<Download> DownloadAsync(ChatAttachment attachment, CancellationToken cancellationToken)
    {
        if (attachment.Kind == ChatAttachmentKind.Contact)
        {
            return new Download(attachment);
        }

        try
        {
            if (await attachment.GetUrlAsync(cancellationToken) is not { } url)
            {
                return new Download(attachment, Problem: DescribeFailure(attachment, $"{client.Name} не выдал ссылку на файл"));
            }

            if (IsTooLarge(attachment.Size))
            {
                return new Download(attachment, Problem: DescribeTooLarge(attachment, attachment.Size!.Value, url));
            }

            using var response = await client.OpenFileAsync(url, cancellationToken);
            if (IsTooLarge(response.Content.Headers.ContentLength))
            {
                return new Download(attachment, Problem: DescribeTooLarge(attachment, response.Content.Headers.ContentLength!.Value, url));
            }

            var name = ChooseFileName(attachment, response.Content.Headers.ContentType?.MediaType);
            var file = await TemporaryFile.SaveAsync(response.Content, name, cancellationToken);
            if (IsTooLarge(file.Size))
            {
                file.Dispose();
                return new Download(attachment, Problem: DescribeTooLarge(attachment, file.Size, url));
            }

            return new Download(attachment, file);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Не удалось скачать вложение ({Attachment})", attachment.Label);
            return new Download(attachment, Problem: DescribeFailure(attachment, ex.Message));
        }
    }

    private bool IsTooLarge(long? size) => size > maxMegabytes * BytesInMegabyte;

    private static string ChooseFileName(ChatAttachment attachment, string? contentType) => attachment.Kind switch
    {
        ChatAttachmentKind.Photo when contentType == "image/jpeg" => "photo.jpg",
        ChatAttachmentKind.Photo when contentType == "image/png" => "photo.png",
        ChatAttachmentKind.Photo => "photo.webp",
        ChatAttachmentKind.Video or ChatAttachmentKind.RoundVideo => "video.mp4",
        ChatAttachmentKind.Voice => "audio.ogg",
        _ => attachment.Name ?? "file",
    };

    // ---------- Отправка ----------

    // Возвращает пустой список, если альбом не собрался или Telegram его не принял.
    private async Task<Message[]> TrySendAlbumAsync(List<Download> downloads, SendOptions options, CancellationToken cancellationToken)
    {
        var items = downloads.Where(download => download.File is not null).Select(download => (download.Attachment, download.File!)).ToList();
        if (items.Count < 2)
        {
            return [];
        }

        try
        {
            return await group.SendAlbumAsync(items, options, cancellationToken);
        }
        catch (ApiRequestException ex) when (ex.IsContentRejected())
        {
            logger.LogWarning("Telegram не принял альбом, отправляю вложения по одному: {Problem}", ex.Message);
            return [];
        }
    }

    private async Task<Message> SendOneAsync(Download download, SendOptions options, CancellationToken cancellationToken)
    {
        var (attachment, file, problem) = download;
        if (problem is not null)
        {
            return await SendProblemAsync(problem, options, cancellationToken);
        }

        try
        {
            return file is null
                ? await SendContactAsync(attachment, options, cancellationToken)
                : await SendFileAsync(attachment, file, options, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && !ex.IsTopicMissing() && !ex.IsReplyTargetMissing())
        {
            logger.LogError(ex, "Не удалось переслать вложение ({Attachment})", attachment.Label);
            return await SendProblemAsync(DescribeFailure(attachment, ex.Message), options, cancellationToken);
        }
    }

    // Если Telegram не принимает файл в родном виде, пробуем более простой.
    private Task<Message> SendFileAsync(ChatAttachment attachment, TemporaryFile file, SendOptions options, CancellationToken cancellationToken)
    {
        Task<Message> AsPhoto() => group.SendPhotoAsync(file, options, cancellationToken);
        Task<Message> AsVideo() => group.SendVideoAsync(file, attachment, options, cancellationToken);
        Task<Message> AsRoundVideo() => group.SendRoundVideoAsync(file, attachment, options, cancellationToken);
        Task<Message> AsVoice() => group.SendVoiceAsync(file, attachment, options, cancellationToken);
        Task<Message> AsAudio() => group.SendAudioAsync(file, attachment, options, cancellationToken);
        Task<Message> AsDocument() => group.SendDocumentAsync(file, options, cancellationToken);

        return attachment.Kind switch
        {
            ChatAttachmentKind.Photo => SendFirstAcceptedAsync(AsPhoto, AsDocument),
            ChatAttachmentKind.Video => SendFirstAcceptedAsync(AsVideo, AsDocument),
            ChatAttachmentKind.RoundVideo => SendFirstAcceptedAsync(AsRoundVideo, AsVideo, AsDocument),
            ChatAttachmentKind.Voice when IsOpus(file) => SendFirstAcceptedAsync(AsVoice, AsAudio),
            ChatAttachmentKind.Voice => AsAudio(),
            _ => AsDocument(),
        };
    }

    private async Task<Message> SendFirstAcceptedAsync(params Func<Task<Message>>[] ways)
    {
        foreach (var send in ways[..^1])
        {
            try
            {
                return await send();
            }
            catch (ApiRequestException ex) when (ex.IsContentRejected())
            {
                logger.LogWarning("Telegram не принял файл, пробую отправить его иначе: {Problem}", ex.Message);
            }
        }

        return await ways[^1]();
    }

    // Голосовым Telegram показывает только звук в формате Opus. Его название записано в самом начале файла.
    private static bool IsOpus(TemporaryFile file)
    {
        using var stream = file.Open();
        var start = new byte[64];
        stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        return Encoding.ASCII.GetString(start).Contains("OpusHead");
    }

    private Task<Message> SendContactAsync(ChatAttachment contact, SendOptions options, CancellationToken cancellationToken)
    {
        var name = FirstNotBlank(contact.Name, ReadVcardField(contact.Vcard, "FN")) ?? "Контакт";
        var phone = FirstNotBlank(contact.Phone, ReadVcardField(contact.Vcard, "TEL"));
        if (phone is null)
        {
            return SendProblemAsync($"👤 Контакт: {Html.Escape(name)} (номера телефона в контакте нет)", options, cancellationToken);
        }

        var isInternationalWithoutPlus = phone.Length >= 10 && phone.All(char.IsAsciiDigit);
        var fullPhone = isInternationalWithoutPlus ? "+" + phone : phone;
        var vcard = contact.Vcard is not null && Encoding.UTF8.GetByteCount(contact.Vcard) <= MaxVcardBytes ? contact.Vcard : null;
        return group.SendContactAsync(fullPhone, name, vcard, options, cancellationToken);
    }

    // Строка визитки выглядит так: «TEL;TYPE=CELL:+79991234567».
    private static string? ReadVcardField(string? vcard, string field)
    {
        foreach (var line in (vcard ?? "").Split('\n'))
        {
            var parts = line.Split(':', 2);
            if (parts.Length == 2 && parts[0].Split(';')[0].Trim().Equals(field, StringComparison.OrdinalIgnoreCase))
            {
                return parts[1];
            }
        }

        return null;
    }

    private static string? FirstNotBlank(params string?[] texts) => texts.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))?.Trim();

    // ---------- Сообщения вместо вложений ----------

    private Task<Message> SendProblemAsync(string problem, SendOptions options, CancellationToken cancellationToken)
    {
        var text = options.Caption is null ? problem : $"{options.Caption}\n\n{problem}";
        return group.SendTextAsync(text, options, cancellationToken);
    }

    private string DescribeTooLarge(ChatAttachment attachment, long size, string url)
        => $"📦 {Html.Escape(attachment.Label!)} ({size / BytesInMegabyte:F1} МБ) больше лимита бота ({maxMegabytes} МБ). "
           + $"Ссылка на файл в {client.Name}:\n\n{Html.Escape(url)}";

    // Если вложение можно посмотреть в мессенджере, даём ссылку на эту страницу.
    private static string DescribeFailure(ChatAttachment attachment, string reason)
    {
        var page = attachment.WebPage is null ? "" : $"\n\n{Html.Escape(attachment.WebPage)}";
        return $"⚠️ Не удалось переслать вложение ({Html.Escape(attachment.Label!)}): {Html.Escape(reason)}{page}";
    }
}
