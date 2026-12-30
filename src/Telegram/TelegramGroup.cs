using BridgeTelegramToMax.Messengers;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace BridgeTelegramToMax.Telegram;

/// <summary>
/// Группа Telegram, в которой работает мост. Если Telegram просит подождать, ждёт и повторяет запрос.
/// Тексты и подписи передаются в HTML.
/// </summary>
public sealed class TelegramGroup(ITelegramBotClient bot, long groupId)
{
    // Больше Telegram ботам не отдаёт.
    private const int MaxDownloadMegabytes = 20;

    // ---------- Темы ----------

    public async Task<int> CreateTopicAsync(string title, CancellationToken cancellationToken)
    {
        var topic = await RepeatIfBusyAsync(() => bot.CreateForumTopic(groupId, title, cancellationToken: cancellationToken), cancellationToken);
        return topic.MessageThreadId;
    }

    public Task RenameTopicAsync(int topicId, string title, CancellationToken cancellationToken)
        => RepeatIfBusyAsync(() => bot.EditForumTopic(groupId, topicId, title, cancellationToken: cancellationToken), cancellationToken);

    // ---------- Текст ----------

    public Task<Message> SendTextAsync(string html, SendOptions options, CancellationToken cancellationToken)
        => RepeatIfBusyAsync(
            () => bot.SendMessage(
                groupId,
                html,
                ParseMode.Html,
                replyParameters: options.Reply,
                messageThreadId: options.TopicId,
                disableNotification: options.IsSilent,
                cancellationToken: cancellationToken),
            cancellationToken);

    /// <summary>
    /// Меняет текст сообщения, а если это вложение, то его подпись.
    /// </summary>
    public async Task EditTextAsync(int messageId, string html, CancellationToken cancellationToken)
    {
        try
        {
            await RepeatIfBusyAsync(
                () => bot.EditMessageText(groupId, messageId, html, ParseMode.Html, cancellationToken: cancellationToken),
                cancellationToken);
        }
        catch (ApiRequestException ex) when (ex.HasNoText())
        {
            await RepeatIfBusyAsync(
                () => bot.EditMessageCaption(groupId, messageId, html, ParseMode.Html, cancellationToken: cancellationToken),
                cancellationToken);
        }
    }

    /// <summary>
    /// Отвечает на сообщение пользователя обычным текстом, без HTML.
    /// </summary>
    public Task ReplyAsync(Message message, string text, CancellationToken cancellationToken)
        => RepeatIfBusyAsync(
            () => bot.SendMessage(
                groupId,
                text,
                replyParameters: message.MessageId,
                messageThreadId: message.MessageThreadId,
                cancellationToken: cancellationToken),
            cancellationToken);

    public Task LikeAsync(Message message, CancellationToken cancellationToken)
        => RepeatIfBusyAsync(() => bot.SetMessageReaction(groupId, message.MessageId, ["👍"], cancellationToken: cancellationToken), cancellationToken);

    // ---------- Вложения ----------

    public Task<Message> SendPhotoAsync(TemporaryFile file, SendOptions options, CancellationToken cancellationToken)
        => SendFileAsync(
            file,
            input => bot.SendPhoto(
                groupId,
                input,
                options.Caption,
                ParseMode.Html,
                replyParameters: options.Reply,
                messageThreadId: options.TopicId,
                disableNotification: options.IsSilent,
                cancellationToken: cancellationToken),
            cancellationToken);

    public Task<Message> SendVideoAsync(TemporaryFile file, ChatAttachment video, SendOptions options, CancellationToken cancellationToken)
        => SendFileAsync(
            file,
            input => bot.SendVideo(
                groupId,
                input,
                options.Caption,
                ParseMode.Html,
                duration: Seconds(video.Duration),
                width: video.Width,
                height: video.Height,
                supportsStreaming: true,
                replyParameters: options.Reply,
                messageThreadId: options.TopicId,
                disableNotification: options.IsSilent,
                cancellationToken: cancellationToken),
            cancellationToken);

    /// <summary>
    /// Отправляет «кружок». Подписи у него не бывает.
    /// </summary>
    public Task<Message> SendRoundVideoAsync(TemporaryFile file, ChatAttachment video, SendOptions options, CancellationToken cancellationToken)
        => SendFileAsync(
            file,
            input => bot.SendVideoNote(
                groupId,
                input,
                duration: Seconds(video.Duration),
                length: video.Width,
                replyParameters: options.Reply,
                messageThreadId: options.TopicId,
                disableNotification: options.IsSilent,
                cancellationToken: cancellationToken),
            cancellationToken);

    public Task<Message> SendVoiceAsync(TemporaryFile file, ChatAttachment voice, SendOptions options, CancellationToken cancellationToken)
        => SendFileAsync(
            file,
            input => bot.SendVoice(
                groupId,
                input,
                options.Caption,
                ParseMode.Html,
                duration: Seconds(voice.Duration),
                replyParameters: options.Reply,
                messageThreadId: options.TopicId,
                disableNotification: options.IsSilent,
                cancellationToken: cancellationToken),
            cancellationToken);

    public Task<Message> SendAudioAsync(TemporaryFile file, ChatAttachment audio, SendOptions options, CancellationToken cancellationToken)
        => SendFileAsync(
            file,
            input => bot.SendAudio(
                groupId,
                input,
                options.Caption,
                ParseMode.Html,
                duration: Seconds(audio.Duration),
                replyParameters: options.Reply,
                messageThreadId: options.TopicId,
                disableNotification: options.IsSilent,
                cancellationToken: cancellationToken),
            cancellationToken);

    public Task<Message> SendDocumentAsync(TemporaryFile file, SendOptions options, CancellationToken cancellationToken)
        => SendFileAsync(
            file,
            input => bot.SendDocument(
                groupId,
                input,
                options.Caption,
                ParseMode.Html,
                replyParameters: options.Reply,
                messageThreadId: options.TopicId,
                disableNotification: options.IsSilent,
                cancellationToken: cancellationToken),
            cancellationToken);

    /// <summary>
    /// Отправляет контакт. Подписи у него не бывает.
    /// </summary>
    public Task<Message> SendContactAsync(string phone, string name, string? vcard, SendOptions options, CancellationToken cancellationToken)
        => RepeatIfBusyAsync(
            () => bot.SendContact(
                groupId,
                phone,
                name,
                vcard: vcard,
                replyParameters: options.Reply,
                messageThreadId: options.TopicId,
                disableNotification: options.IsSilent,
                cancellationToken: cancellationToken),
            cancellationToken);

    /// <summary>
    /// Отправляет несколько вложений одним сообщением. Подпись получает первое.
    /// </summary>
    public Task<Message[]> SendAlbumAsync(
        IReadOnlyList<(ChatAttachment Attachment, TemporaryFile File)> items,
        SendOptions options,
        CancellationToken cancellationToken)
        => RepeatIfBusyAsync(
            async () =>
            {
                var streams = items.Select(item => item.File.Open()).ToList();
                try
                {
                    var album = items.Zip(streams, (item, stream) => CreateAlbumItem(item.Attachment, InputFile.FromStream(stream, item.File.Name))).ToList();
                    album[0].Caption = options.Caption;
                    album[0].ParseMode = ParseMode.Html;
                    return await bot.SendMediaGroup(
                        groupId,
                        album.Cast<IAlbumInputMedia>(),
                        replyParameters: options.Reply,
                        messageThreadId: options.TopicId,
                        disableNotification: options.IsSilent,
                        cancellationToken: cancellationToken);
                }
                finally
                {
                    streams.ForEach(stream => stream.Dispose());
                }
            },
            cancellationToken);

    /// <summary>
    /// Скачивает файл, который пользователь прислал в группу.
    /// </summary>
    public async Task<byte[]> DownloadAsync(string fileId, CancellationToken cancellationToken)
    {
        var file = await bot.GetFile(fileId, cancellationToken);
        if (file.FileSize > MaxDownloadMegabytes * 1024 * 1024)
        {
            throw new InvalidOperationException($"вложение больше {MaxDownloadMegabytes} МБ, Telegram не отдаёт такие файлы боту");
        }

        using var content = new MemoryStream();
        await bot.DownloadFile(file.FilePath!, content, cancellationToken);
        return content.ToArray();
    }

    private static InputMedia CreateAlbumItem(ChatAttachment attachment, InputFile file) => attachment.Kind switch
    {
        ChatAttachmentKind.Photo => new InputMediaPhoto(file),
        ChatAttachmentKind.Video => new InputMediaVideo(file)
        {
            SupportsStreaming = true,
            Duration = Seconds(attachment.Duration) ?? 0,
            Width = attachment.Width ?? 0,
            Height = attachment.Height ?? 0,
        },
        _ => new InputMediaDocument(file),
    };

    private static int? Seconds(TimeSpan? duration) => duration is { } value ? (int)Math.Round(value.TotalSeconds) : null;

    private static Task<Message> SendFileAsync(TemporaryFile file, Func<InputFile, Task<Message>> send, CancellationToken cancellationToken)
        => RepeatIfBusyAsync(
            async () =>
            {
                await using var stream = file.Open(); // для каждой попытки файл открываем заново
                return await send(InputFile.FromStream(stream, file.Name));
            },
            cancellationToken);

    private static Task RepeatIfBusyAsync(Func<Task> request, CancellationToken cancellationToken)
        => RepeatIfBusyAsync(
            async () =>
            {
                await request();
                return true;
            },
            cancellationToken);

    private static async Task<T> RepeatIfBusyAsync<T>(Func<Task<T>> request, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return await request();
            }
            catch (ApiRequestException ex) when (ex.Parameters?.RetryAfter is not null)
            {
                await Task.Delay(TimeSpan.FromSeconds(ex.Parameters.RetryAfter.Value + 1), cancellationToken);
            }
        }
    }
}
