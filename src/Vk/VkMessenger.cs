using BridgeTelegramToMax.Accounts;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using Microsoft.Extensions.Options;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Подключение аккаунта ВК: вход по cookie из браузера.
/// </summary>
public sealed class VkMessenger(IOptions<VkConfig> config, IOptions<BridgeConfig> bridgeConfig, ILoggerFactory loggerFactory) : IMessenger
{
    private const string CookiesAnswer = "Cookies";

    public string Id => "vk";

    public string Name => "ВК";

    public IReadOnlyList<SetupQuestion> SetupQuestions { get; } =
    [
        new(CookiesAnswer,
            "Нужны cookie из браузера, в котором вы вошли в ВК:"
            + "\n1. Войдите в аккаунт на vk.ru."
            + "\n2. Откройте новую вкладку, нажмите F12 и выберите Network."
            + "\n3. В этой же вкладке перейдите на https://login.vk.ru."
            + "\n4. В списке выберите самый первый запрос, login.vk.ru, затем Headers → Request Headers → Cookie."
            + "\n\nСкопируйте значение Cookie целиком и отправьте сюда. Сообщение с ним бот удалит."),
    ];

    public IMessengerClient CreateClient(Account account, Action saveAccount)
    {
        void SetCookies(VkCookies newCookies)
            => account.Credentials = new Dictionary<string, string> { [CookiesAnswer] = newCookies.ToString() };

        // Пользователь присылает все cookie сразу, а хранить нужно только две.
        var cookies = VkCookies.Parse(account.Credentials[CookiesAnswer]);
        SetCookies(cookies);

        void SaveCookies(VkCookies newCookies)
        {
            SetCookies(newCookies);
            saveAccount();
        }

        var login = new VkLogin(cookies, SaveCookies, config.Value, loggerFactory.CreateLogger<VkLogin>());
        return new VkClient(Name, login, config.Value, bridgeConfig.Value, loggerFactory);
    }
}
