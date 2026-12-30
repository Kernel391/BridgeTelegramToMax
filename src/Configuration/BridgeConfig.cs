using System.ComponentModel.DataAnnotations;

namespace BridgeTelegramToMax.Configuration;

/// <summary>
/// Настройки моста, одинаковые для всех мессенджеров.
/// </summary>
public class BridgeConfig
{
    public const string SectionName = "BridgeConfig";

    /// <summary>
    /// Для скольких самых свежих чатов создать темы сразу после подключения. Остальные получат тему, когда в них
    /// напишут. 0: не создавать.
    /// </summary>
    [Range(0, 20)]
    public int InitialChatCount { get; set; } = 20;

    /// <summary>
    /// Сколько последних сообщений показать в каждой из этих тем.
    /// </summary>
    [Range(1, 100)]
    public int InitialMessageCount { get; set; } = 10;

    /// <summary>
    /// Сколько ждать перед первой попыткой восстановить связь. Дальше пауза каждый раз удваивается.
    /// </summary>
    [Range(1, 300)]
    public int ReconnectDelaySeconds { get; set; } = 5;
}
