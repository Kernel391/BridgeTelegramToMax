namespace BridgeTelegramToMax.Accounts;

/// <summary>
/// Аккаунт мессенджера, подключённый к группе Telegram.
/// </summary>
public sealed class Account
{
    /// <summary>
    /// Название папки, в которой мост хранит темы и сообщения этого аккаунта.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public long GroupId { get; set; }

    /// <summary>
    /// Название группы на момент подключения. Нужно только для журнала.
    /// </summary>
    public string? GroupTitle { get; set; }

    /// <summary>
    /// Идентификатор мессенджера, см. <see cref="Messengers.IMessenger.Id"/>.
    /// </summary>
    public string MessengerId { get; set; } = "";

    /// <summary>
    /// Данные для входа: ответы на вопросы настройки.
    /// </summary>
    public Dictionary<string, string> Credentials { get; set; } = [];
}
