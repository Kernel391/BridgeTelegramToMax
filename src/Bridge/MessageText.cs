using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Telegram;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Текст сообщения для Telegram: имя автора, сам текст, вложения, которые нельзя переслать, и цитаты.
/// </summary>
/// <param name="Parts">Готовый HTML. Обычно это одно сообщение, но длинный текст делится на несколько.</param>
/// <param name="FitsCaption">Текст достаточно короткий, чтобы стать подписью к вложению.</param>
public sealed record MessageText(IReadOnlyList<string> Parts, bool FitsCaption)
{
    private const int MaxPartLength = 4096;
    private const int MaxTextPieceLength = 3800; // короче всего сообщения, чтобы в него поместилось и имя автора
    private const int MaxCaptionLength = 1024;
    private const int MaxQuoteLength = 300;

    private const string OwnMark = "🟢";
    private const string OthersMark = "🔵";
    private const string UnknownAuthor = "Неизвестный";

    /// <summary>
    /// Кусок текста, который нельзя делить. Length: длина без разметки, потому что Telegram ограничивает именно её.
    /// </summary>
    private sealed record Block(string Html, int Length);

    /// <param name="isTelegramReply">Telegram сам покажет сообщение, на которое это отвечает, и цитата не нужна.</param>
    /// <param name="showTime">Подписать временем отправки.</param>
    public static async Task<MessageText> CreateAsync(
        ChatMessage message,
        ChatNames names,
        bool isTelegramReply,
        bool showTime,
        CancellationToken cancellationToken)
    {
        var blocks = new List<Block> { await CreateHeaderAsync(message, names, showTime, cancellationToken) };
        blocks.AddRange(SplitText(message.Text).Select(text => new Block(Html.Escape(text), text.Length)));
        blocks.AddRange(message.Attachments.Where(attachment => !AttachmentsToTelegram.CanSend(attachment)).Select(DescribeUnsent).OfType<Block>());

        foreach (var quote in message.Quotes.Where(quote => !(isTelegramReply && quote.Kind == ChatQuoteKind.Reply)))
        {
            blocks.Add(await DescribeQuoteAsync(quote, names, cancellationToken));
        }

        var parts = JoinIntoParts(blocks);
        return new MessageText(parts.Select(part => part.Html).ToList(), FitsCaption: parts is [{ Length: <= MaxCaptionLength }]);
    }

    // Кто написал и, если нужно, когда. Все сообщения отправляет бот, поэтому свои и чужие отличаем цветной меткой.
    private static async Task<Block> CreateHeaderAsync(ChatMessage message, ChatNames names, bool showTime, CancellationToken cancellationToken)
    {
        var mark = names.IsOwn(message) ? OwnMark : OthersMark;
        var author = await names.FindSenderAsync(message, cancellationToken) ?? UnknownAuthor;
        var time = showTime ? message.SentAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "";
        var timeHtml = showTime ? $" <i>{time}</i>" : "";
        return new Block($"{mark} <b>{Html.Escape(author)}</b>{timeHtml}", mark.Length + author.Length + time.Length + 2);
    }

    private static List<string> SplitText(string text)
    {
        var pieces = new List<string>();
        while (text.Length > MaxTextPieceLength)
        {
            // Стараемся резать по пробелу или переводу строки, но не ближе середины.
            var space = text.LastIndexOfAny(['\n', ' '], MaxTextPieceLength - 1, MaxTextPieceLength / 2);
            var pieceLength = space > 0 ? space + 1 : MaxTextPieceLength;
            pieces.Add(text[..pieceLength]);
            text = text[pieceLength..];
        }

        if (text != "")
        {
            pieces.Add(text);
        }

        return pieces;
    }

    // Возвращает null для вложений, о которых сообщать незачем.
    private static Block? DescribeUnsent(ChatAttachment attachment) => attachment switch
    {
        { Label: null } => null,
        { Label: var label, WebPage: null } => new Block($"<i>[{Html.Escape(label)}]</i>", label.Length + 2),
        { Label: var label, WebPage: var page } => new Block($"🔗 <a href=\"{Html.Escape(page)}\">{Html.Escape(label)}</a>", label.Length + 3),
    };

    private static async Task<Block> DescribeQuoteAsync(ChatQuote quote, ChatNames names, CancellationToken cancellationToken)
    {
        var author = await names.FindSenderAsync(quote.Message, cancellationToken) ?? UnknownAuthor;
        var chat = quote.ChatName is null ? "" : $" ({quote.ChatName})";
        var title = quote.Kind == ChatQuoteKind.Forward
            ? $"↪ Переслано: {author}{chat}"
            : $"↩ {author}";

        var text = !string.IsNullOrWhiteSpace(quote.Message.Text)
            ? quote.Message.Text
            : string.Join(", ", quote.Message.Attachments.Select(attachment => attachment.Label).OfType<string>());
        if (text.Length > MaxQuoteLength)
        {
            text = text[..(MaxQuoteLength - 1)] + "…";
        }

        return new Block($"<blockquote><b>{Html.Escape(title)}</b>\n{Html.Escape(text)}</blockquote>", title.Length + text.Length);
    }

    // Складывает куски в сообщения: в каждое столько, сколько помещается.
    private static List<Block> JoinIntoParts(List<Block> blocks)
    {
        var parts = new List<Block>();
        foreach (var block in blocks)
        {
            if (parts.LastOrDefault() is { } last && last.Length + 1 + block.Length <= MaxPartLength)
            {
                parts[^1] = new Block($"{last.Html}\n{block.Html}", last.Length + 1 + block.Length);
            }
            else
            {
                parts.Add(block);
            }
        }

        return parts;
    }
}
