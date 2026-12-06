namespace BridgeTelegramToMax.Configuration;

/// <summary>
/// Подключение аккаунта MAX к группе Telegram, в General которой выполнили /start.
/// </summary>
public sealed class Connection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public long GroupChatId { get; set; }

    public string Token { get; set; } = string.Empty;

    public string DeviceId { get; set; } = string.Empty;
}
