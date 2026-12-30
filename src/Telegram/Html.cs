namespace BridgeTelegramToMax.Telegram;

/// <summary>
/// Готовит обычный текст к вставке в HTML для Telegram.
/// </summary>
public static class Html
{
    public static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
