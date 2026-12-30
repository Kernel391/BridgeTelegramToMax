using System.ComponentModel.DataAnnotations;

namespace BridgeTelegramToMax.Configuration;

public class MaxConfig
{
    public const string SectionName = "MaxConfig";

    public string WebSocketUrl { get; set; } = "wss://api.oneme.ru/websocket";

    /// <summary>
    /// Версия веб-клиента MAX, за которую себя выдаёт мост.
    /// </summary>
    public string AppVersion { get; set; } = "26.11.3";

    public string UserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36";

    [Range(1, 300)]
    public int PingIntervalSeconds { get; set; } = 30;

    [Range(1, 300)]
    public int ReconnectDelaySeconds { get; set; } = 5;

    /// <summary>
    /// Сколько последних сообщений из всех чатов вместе показать после запуска моста. 0: не показывать.
    /// </summary>
    [Range(0, 100)]
    public int InitialMessageCount { get; set; } = 20;

    /// <summary>
    /// Сколько секунд ждать, пока MAX обработает загруженный файл. Без этого отправить его нельзя.
    /// </summary>
    [Range(1, 600)]
    public int FileProcessingTimeoutSeconds { get; set; } = 60;
}
