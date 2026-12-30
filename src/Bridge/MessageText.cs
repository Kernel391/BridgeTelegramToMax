using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Telegram;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Текст сообщения для Telegram: имя автора, сам текст и цитата.
/// </summary>
/// <param name="Parts">Готовый HTML. Обычно это одно сообщение, но длинный текст делится на несколько.</param>
/// <param name="FitsCaption">Текст достаточно короткий, чтобы стать подписью к вложению.</param>
public sealed record MessageText(IReadOnlyList<string> Parts, bool FitsCaption)
{
    // Telegram разрешает 4096 знаков в сообщении, но мы оставляем запас.
    private const int MaxPartLength = 3800;
    private const int MaxCaptionLength = 1024;
    private const int MaxQuoteLength = 300;

    /// <param name="isTelegramReply">Telegram сам покажет сообщение, на которое это отвечает, и цитата не нужна.</param>
    public static async Task<MessageText> CreateAsync(
        ChatMessage message,
        ChatNames names,
        bool isTelegramReply,
        CancellationToken cancellationToken)
    {
        // В личном чате имя собеседника уже есть в названии темы, поэтому подписываем только свои сообщения.
        var chat = await names.FindChatAsync(message.ChatId, cancellationToken);
        var needsAuthor = message.IsOwn || chat is not { IsDirect: true };
        var author = needsAuthor ? await names.FindSenderAsync(message, cancellationToken) : null;
        var authorHtml = string.IsNullOrEmpty(author) ? "" : $"<b>{Html.Escape(author)}</b>";

        var isShownByTelegram = isTelegramReply && message.Quote?.Kind == ChatQuoteKind.Reply;
        var (quoteTitle, quoteText) = isShownByTelegram ? ("", "") : await DescribeQuoteAsync(message.Quote, names, cancellationToken);
        var quoteHtml = quoteTitle == "" ? "" : $"<blockquote><b>{Html.Escape(quoteTitle)}</b>\n{Html.Escape(quoteText)}</blockquote>";

        // Вложения, которые нельзя переслать (например, стикер), обозначаем словом.
        var unsentLabels = message.Attachments
            .Where(attachment => !AttachmentsToTelegram.CanSend(attachment) && attachment.Label is not null)
            .Select(attachment => $"<i>[{Html.Escape(attachment.Label!)}]</i>");
        var unsentHtml = string.Join("\n", unsentLabels);

        // Ограничения Telegram относятся к тексту без разметки.
        var length = (author?.Length ?? 0) + message.Text.Length + unsentHtml.Length + quoteTitle.Length + quoteText.Length;
        var parts = length <= MaxPartLength
            ? [JoinLines(authorHtml, Html.Escape(message.Text), unsentHtml, quoteHtml)]
            : SplitLongText(message.Text, authorHtml, JoinLines(unsentHtml, quoteHtml));
        parts.RemoveAll(string.IsNullOrEmpty);
        return new MessageText(parts, FitsCaption: parts.Count == 1 && length <= MaxCaptionLength);
    }

    private static async Task<(string Title, string Text)> DescribeQuoteAsync(ChatQuote? quote, ChatNames names, CancellationToken cancellationToken)
    {
        if (quote is null)
        {
            return ("", "");
        }

        var author = await names.FindSenderAsync(quote.Message, cancellationToken);
        var chat = quote.ChatName is null ? "" : $" ({quote.ChatName})";
        var title = quote.Kind == ChatQuoteKind.Forward
            ? $"↪ Переслано от {author ?? "неизвестного"}{chat}"
            : $"↩ {author ?? "Неизвестный"}";

        var text = !string.IsNullOrWhiteSpace(quote.Message.Text)
            ? quote.Message.Text
            : string.Join(", ", quote.Message.Attachments.Select(attachment => attachment.Label).OfType<string>());
        return (title, text.Length > MaxQuoteLength ? text[..(MaxQuoteLength - 1)] + "…" : text);
    }

    // Имя автора остаётся в первом сообщении, а цитата уходит последним.
    private static List<string> SplitLongText(string text, string authorHtml, string lastPart)
    {
        var parts = new List<string>();
        while (text.Length > MaxPartLength)
        {
            // Стараемся резать по пробелу или переводу строки, но не ближе середины.
            var space = text.LastIndexOfAny(['\n', ' '], MaxPartLength - 1, MaxPartLength / 2);
            var partLength = space > 0 ? space + 1 : MaxPartLength;
            parts.Add(Html.Escape(text[..partLength]));
            text = text[partLength..];
        }

        parts.Add(Html.Escape(text));
        parts[0] = JoinLines(authorHtml, parts[0]);
        parts.Add(lastPart);
        return parts;
    }

    private static string JoinLines(params string[] lines) => string.Join("\n", lines.Where(line => line != ""));
}
