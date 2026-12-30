using BridgeTelegramToMax.Accounts;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using Microsoft.Extensions.Options;

namespace BridgeTelegramToMax.Max;

/// <summary>
/// Подключение аккаунта MAX: вход по токену и ID устройства из браузера.
/// </summary>
public sealed class MaxMessenger(IOptions<MaxConfig> config, IOptions<BridgeConfig> bridgeConfig, ILoggerFactory loggerFactory) : IMessenger
{
    public string Id => "max";

    public string Name => "MAX";

    public IReadOnlyList<SetupQuestion> SetupQuestions { get; } =
    [
        new("Token",
            "Откройте web.max.ru, войдите в аккаунт, затем DevTools (F12) → Application → Local Storage → https://web.max.ru."
            + "\n\nОтправьте значение ключа __oneme_auth (токен). Сообщение с ним бот удалит."),
        new("DeviceId", "Теперь отправьте значение ключа __oneme_device_id."),
    ];

    public IMessengerClient CreateClient(Account account, Action saveAccount)
        => new MaxClient(Name, account.Credentials["Token"], account.Credentials["DeviceId"], config.Value, bridgeConfig.Value, loggerFactory);
}
