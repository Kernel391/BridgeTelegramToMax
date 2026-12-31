using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Storage;
using BridgeTelegramToMax.Telegram;
using Telegram.Bot.Types;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Отправляет в мессенджер то, что пользователь написал в теме Telegram.
/// </summary>
public sealed class MessagesFromTelegram(
    TelegramGroup group,
    IMessengerClient client,
    TopicStore topics,
    MessageLinks links,
    ILogger logger)
{
    // Сообщения, написанные, пока мост был выключен, не отправляем: они могли устареть.
    private static readonly TimeSpan MaxMessageAge = TimeSpan.FromMinutes(2);

    // Альбом приходит из Telegram отдельными сообщениями. Столько ждём остальные, чтобы отправить всё вместе.
    private static readonly TimeSpan AlbumWaitTime = TimeSpan.FromSeconds(1.5);

    private readonly Dictionary<string, List<Message>> _incompleteAlbums = [];

    public async Task SendAsync(Message message, CancellationToken cancellationToken)
    {
        if (topics.FindChat(message.MessageThreadId!.Value) is not { } chatId)
        {
            logger.LogInformation("Тема {TopicId} не связана ни с одним чатом, сообщение не отправлено", message.MessageThreadId);
            return;
        }

        var hasAttachment = message.Photo is not null || message.Document is not null;
        if (string.IsNullOrEmpty(message.Text) && !hasAttachment)
        {
            await TryReplyAsync(message, $"В {client.Name} можно отправлять только текст, картинки и файлы.", cancellationToken);
        }
        else if (DateTime.UtcNow - message.Date > MaxMessageAge)
        {
            await TryReplyAsync(message, $"⏱ Бот был недоступен, сообщение не отправлено в {client.Name}.", cancellationToken);
        }
        else if (message.MediaGroupId is { } albumId)
        {
            AddToAlbum(albumId, message, chatId);
        }
        else
        {
            await SendAsOneAsync([message], chatId, cancellationToken);
        }
    }

    private void AddToAlbum(string albumId, Message message, long chatId)
    {
        lock (_incompleteAlbums)
        {
            if (_incompleteAlbums.TryGetValue(albumId, out var album))
            {
                album.Add(message);
                return;
            }

            _incompleteAlbums[albumId] = [message];
        }

        _ = SendAlbumLaterAsync(albumId, chatId);
    }

    private async Task SendAlbumLaterAsync(string albumId, long chatId)
    {
        await Task.Delay(AlbumWaitTime);

        List<Message>? album;
        lock (_incompleteAlbums)
        {
            _incompleteAlbums.Remove(albumId, out album);
        }

        await SendAsOneAsync(album!, chatId, CancellationToken.None);
    }

    // Отправляет одно сообщение или целый альбом. Получилось или нет, показывает на первом сообщении.
    private async Task SendAsOneAsync(List<Message> messages, long chatId, CancellationToken cancellationToken)
    {
        var first = messages[0];
        using var _ = logger.BeginScope("чат {ChatId}, сообщение Telegram {TelegramMessageId}", chatId, first.MessageId);

        try
        {
            var text = messages.Select(message => message.Text ?? message.Caption).FirstOrDefault(text => !string.IsNullOrEmpty(text)) ?? "";
            var attachments = new List<OutgoingAttachment>();
            foreach (var message in messages.Where(message => message.Text is null))
            {
                attachments.Add(await DownloadAttachmentAsync(message, cancellationToken));
            }

            var repliedMessage = FindRepliedMessage(first);
            var replyTo = repliedMessage is null ? null : links.FindMessengerMessage(repliedMessage.MessageId);
            var sentMessageId = await client.SendMessageAsync(chatId, text, attachments, replyTo, cancellationToken);
            messages.ForEach(message => links.Add(chatId, sentMessageId, message.MessageId));
            logger.LogInformation("Отправлено в мессенджер, вложений: {AttachmentCount}", attachments.Count);

            if (repliedMessage is not null && replyTo is null)
            {
                await TryReplyAsync(
                    first,
                    $"Сообщение отправлено без ответа: бот не помнит, на какое сообщение {client.Name} оно отвечает.",
                    cancellationToken);
            }
            else
            {
                await group.LikeAsync(first, cancellationToken);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Не удалось отправить сообщение в мессенджер");
            await TryReplyAsync(first, $"❌ Не отправлено в {client.Name}: {ex.Message}", cancellationToken);
        }
    }

    // Любое сообщение темы Telegram считает ответом на её создание, если это не ответ на что-то другое.
    private static Message? FindRepliedMessage(Message message)
        => message.ReplyToMessage?.MessageId == message.MessageThreadId ? null : message.ReplyToMessage;

    private async Task<OutgoingAttachment> DownloadAttachmentAsync(Message message, CancellationToken cancellationToken)
    {
        if (message.Document is { } document)
        {
            return new OutgoingAttachment(
                await group.DownloadAsync(document.FileId, cancellationToken),
                document.FileName ?? "file",
                document.MimeType ?? "application/octet-stream",
                IsPhoto: false);
        }

        // Telegram присылает фото сразу в нескольких размерах.
        var largest = message.Photo!.MaxBy(size => size.Width * size.Height)!;
        return new OutgoingAttachment(await group.DownloadAsync(largest.FileId, cancellationToken), "photo.jpg", "image/jpeg", IsPhoto: true);
    }

    private async Task TryReplyAsync(Message message, string text, CancellationToken cancellationToken)
    {
        try
        {
            await group.ReplyAsync(message, text, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Не удалось ответить в Telegram: {Text}", text);
        }
    }
}
