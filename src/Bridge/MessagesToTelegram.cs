using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Storage;
using BridgeTelegramToMax.Telegram;
using Telegram.Bot.Exceptions;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Пересылает сообщения мессенджера в Telegram: у каждого чата своя тема.
/// </summary>
public sealed class MessagesToTelegram(
    TelegramGroup group,
    IMessengerClient client,
    AttachmentsToTelegram attachmentsToTelegram,
    TopicStore topics,
    MessageLinks links,
    ILogger logger)
{
    private const int MaxTopicTitleLength = 128;

    // Telegram показывает время пересылки. Если сообщение старше, пишем настоящее время и доставляем его без звука.
    private static readonly TimeSpan OldMessageAge = TimeSpan.FromMinutes(10);

    private readonly ChatNames _names = new(client, logger);

    public Task ForwardAsync(ChatMessage message, CancellationToken cancellationToken)
    {
        switch (message.Status)
        {
            case ChatMessageStatus.New:
                return ForwardNewAsync(message, cancellationToken);

            case ChatMessageStatus.Edited:
                return SendToTopicAsync(message, topicId => ForwardEditAsync(message, topicId, cancellationToken), cancellationToken);

            case ChatMessageStatus.Removed:
                return ForwardRemovalAsync(message, cancellationToken);

            default:
                logger.LogWarning("Сообщение с неизвестным статусом не переслано");
                return Task.CompletedTask;
        }
    }

    // ---------- Новое сообщение ----------

    private async Task ForwardNewAsync(ChatMessage message, CancellationToken cancellationToken)
    {
        if (!IsAlreadyInTopic(message))
        {
            await SendToTopicAsync(message, topicId => SendNewAsync(message, topicId, cancellationToken), cancellationToken);
        }

        RememberAsLast(message);
    }

    private bool IsAlreadyInTopic(ChatMessage message)
        => message.IsSentByBridge
           || message.Id <= topics.FindTopic(message.ChatId)?.LastMessageId
           || links.FindTelegramMessage(message.ChatId, message.Id) is not null;

    private void RememberAsLast(ChatMessage message)
    {
        if (topics.FindTopic(message.ChatId) is { } topic && topic.LastMessageId < message.Id)
        {
            topic.LastMessageId = message.Id;
            topics.Save(message.ChatId, topic);
        }
    }

    private async Task SendNewAsync(ChatMessage message, int topicId, CancellationToken cancellationToken)
    {
        var isOld = DateTimeOffset.UtcNow - message.SentAt > OldMessageAge;
        var options = new SendOptions(topicId, FindReplyTarget(message), IsSilent: isOld);
        try
        {
            await SendNewAsync(message, options, isOld, cancellationToken);
        }
        catch (ApiRequestException ex) when (ex.IsReplyTargetMissing())
        {
            // Сообщение, на которое отвечаем, удалили в Telegram. Без него ответ оформится цитатой.
            await SendNewAsync(message, options with { ReplyTo = null }, isOld, cancellationToken);
        }
    }

    private async Task SendNewAsync(ChatMessage message, SendOptions options, bool showTime, CancellationToken cancellationToken)
    {
        var text = await MessageText.CreateAsync(message, _names, isTelegramReply: options.ReplyTo is not null, showTime, cancellationToken);
        var attachments = FindAttachments(message);

        // Короткий текст становится подписью первого вложения, остальной идёт отдельными сообщениями перед вложениями.
        if (text.FitsCaption && attachments.Count > 0 && AttachmentsToTelegram.CanHaveCaption(attachments[0]))
        {
            options = options with { Caption = text.Parts[0] };
        }
        else
        {
            foreach (var part in text.Parts)
            {
                var sentText = await group.SendTextAsync(part, options, cancellationToken);
                links.Add(message.ChatId, message.Id, sentText.MessageId);
                options = options.ForNextPart();
            }
        }

        foreach (var sentAttachment in await attachmentsToTelegram.SendAsync(attachments, options, cancellationToken))
        {
            links.Add(message.ChatId, message.Id, sentAttachment.MessageId);
        }
    }

    // У пересланного сообщения могут быть свои вложения.
    private static List<ChatAttachment> FindAttachments(ChatMessage message)
    {
        var forwarded = message.Quotes.Where(quote => quote.Kind == ChatQuoteKind.Forward).SelectMany(quote => quote.Message.Attachments);
        return message.Attachments.Concat(forwarded).Where(AttachmentsToTelegram.CanSend).ToList();
    }

    private int? FindReplyTarget(ChatMessage message)
        => message.Quotes.FirstOrDefault(quote => quote.Kind == ChatQuoteKind.Reply) is { } reply
            ? links.FindTelegramMessage(message.ChatId, reply.Message.Id)
            : null;

    // ---------- Правка и удаление ----------

    private async Task ForwardEditAsync(ChatMessage message, int topicId, CancellationToken cancellationToken)
    {
        var text = await MessageText.CreateAsync(message, _names, isTelegramReply: FindReplyTarget(message) is not null, showTime: false, cancellationToken);
        var newText = text.Parts.FirstOrDefault() ?? "";

        if (links.FindTelegramMessage(message.ChatId, message.Id) is { } telegramMessageId)
        {
            try
            {
                await group.EditTextAsync(telegramMessageId, $"{newText}\n<i>(изменено)</i>", cancellationToken);
                return;
            }
            catch (ApiRequestException ex) when (ex.IsNotModified())
            {
                return;
            }
            catch (ApiRequestException ex) when (ex.IsContentRejected())
            {
                logger.LogWarning("Не удалось исправить сообщение Telegram {TelegramMessageId}: {Problem}", telegramMessageId, ex.Message);
            }
        }

        // Исправить нечего или не вышло: присылаем новый текст отдельно.
        var sent = await group.SendTextAsync($"✏️ <i>Сообщение изменено</i>\n{newText}", new SendOptions(topicId), cancellationToken);
        links.Add(message.ChatId, message.Id, sent.MessageId);
    }

    // Само сообщение в Telegram не удаляем, только отмечаем: оно ещё может понадобиться.
    private async Task ForwardRemovalAsync(ChatMessage message, CancellationToken cancellationToken)
    {
        var topic = topics.FindTopic(message.ChatId);
        var telegramMessageId = links.FindTelegramMessage(message.ChatId, message.Id);
        if (topic is null || telegramMessageId is null)
        {
            return;
        }

        try
        {
            await group.SendTextAsync(
                $"🗑 <i>Сообщение удалено в {client.Name}</i>",
                new SendOptions(topic.TopicId, telegramMessageId),
                cancellationToken);
        }
        catch (ApiRequestException ex) when (ex.ErrorCode == 400)
        {
            logger.LogWarning("Не удалось отметить удаление сообщения: {Problem}", ex.Message);
        }
    }

    // ---------- Темы ----------

    // Отправляет в тему чата. Если её ещё нет или её удалили, создаёт новую.
    private async Task SendToTopicAsync(ChatMessage message, Func<int, Task> send, CancellationToken cancellationToken)
    {
        var title = await FindTopicTitleAsync(message, cancellationToken);
        if (topics.FindTopic(message.ChatId) is { } topic)
        {
            try
            {
                await UpdateTemporaryTitleAsync(message.ChatId, topic, title, cancellationToken);
                await send(topic.TopicId);
                return;
            }
            catch (ApiRequestException ex) when (ex.IsTopicMissing())
            {
                logger.LogWarning("Тему {TopicId} удалили, создаю новую", topic.TopicId);
            }
        }

        await send(await CreateTopicAsync(message.ChatId, title, cancellationToken));
    }

    // Личный чат называется именем собеседника. Возвращает null, если название пока неизвестно.
    private async Task<string?> FindTopicTitleAsync(ChatMessage message, CancellationToken cancellationToken)
    {
        var chatTitle = await _names.FindChatTitleAsync(message.ChatId, cancellationToken);
        var sender = await _names.FindSenderAsync(message, cancellationToken);
        var title = !string.IsNullOrWhiteSpace(chatTitle) ? chatTitle
            : _names.IsOwn(message) || string.IsNullOrWhiteSpace(sender) ? null
            : sender;
        return title?.Length > MaxTopicTitleLength ? title[..(MaxTopicTitleLength - 1)] + "…" : title;
    }

    private async Task<int> CreateTopicAsync(long chatId, string? title, CancellationToken cancellationToken)
    {
        var topicId = await group.CreateTopicAsync(title ?? $"Чат {chatId}", cancellationToken);
        topics.Save(chatId, new ChatTopic { TopicId = topicId, HasTemporaryTitle = title is null });
        logger.LogInformation("Создана тема {TopicId}", topicId);
        return topicId;
    }

    private async Task UpdateTemporaryTitleAsync(long chatId, ChatTopic topic, string? title, CancellationToken cancellationToken)
    {
        if (!topic.HasTemporaryTitle || title is null)
        {
            return;
        }

        try
        {
            await group.RenameTopicAsync(topic.TopicId, title, cancellationToken);
            topic.HasTemporaryTitle = false;
            topics.Save(chatId, topic);
        }
        catch (ApiRequestException ex) when (!ex.IsTopicMissing())
        {
            logger.LogWarning("Не удалось переименовать тему {TopicId}: {Problem}", topic.TopicId, ex.Message);
        }
    }
}
