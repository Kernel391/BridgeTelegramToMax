using System.ComponentModel.DataAnnotations;

namespace BridgeTelegramToMax.Configuration;

/// <summary>
/// Настройки Telegram-стороны моста.
/// </summary>
public class TelegramConfig
{
    public const string SectionName = "TelegramConfig";

    /// <summary>
    /// Токен бота от @BotFather.
    /// </summary>
    [Required]
    public string ApiToken { get; set; } = string.Empty;

    /// <summary>
    /// Файл больше этого размера бот не отправляет, а присылает ссылку на него. Официальный Bot API принимает до
    /// 50 МБ, свой сервер Bot API до 2000.
    /// </summary>
    [Range(1, 2000)]
    public int MaxUploadMegabytes { get; set; } = 50;

    /// <summary>
    /// Папка, в которой мост хранит подключённые аккаунты и их темы. В Docker её нужно вынести на постоянный том.
    /// </summary>
    public string StatePath { get; set; } = "state";
}
