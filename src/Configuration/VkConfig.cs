namespace BridgeTelegramToMax.Configuration;

/// <summary>
/// Настройки ВК. Менять их обычно не нужно.
/// </summary>
public class VkConfig
{
    public const string SectionName = "VkConfig";

    public string SiteUrl { get; set; } = "https://vk.ru";

    public string LoginUrl { get; set; } = "https://login.vk.ru";

    public string ApiUrl { get; set; } = "https://web.api.vk.ru";

    /// <summary>
    /// Версия API, которой пользуется веб-версия ВК.
    /// </summary>
    public string ApiVersion { get; set; } = "5.282";

    public string UserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36";
}
