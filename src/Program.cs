using BridgeTelegramToMax.Accounts;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Max;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Telegram;
using BridgeTelegramToMax.Vk;
using Microsoft.Extensions.Options;
using Telegram.Bot;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

// Журнал: каждая запись в одну строку, со временем и контекстом (какая группа, какой чат).
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
    options.IncludeScopes = true;
});

services.AddOptions<TelegramConfig>().BindConfiguration(TelegramConfig.SectionName).ValidateDataAnnotations().ValidateOnStart();
services.AddOptions<BridgeConfig>().BindConfiguration(BridgeConfig.SectionName).ValidateDataAnnotations().ValidateOnStart();
services.AddOptions<MaxConfig>().BindConfiguration(MaxConfig.SectionName).ValidateDataAnnotations().ValidateOnStart();
services.AddOptions<VkConfig>().BindConfiguration(VkConfig.SectionName).ValidateDataAnnotations().ValidateOnStart();

services.AddSingleton<ITelegramBotClient>(provider =>
{
    var config = provider.GetRequiredService<IOptions<TelegramConfig>>().Value;
    var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) }; // большие видео загружаются долго
    return new TelegramBotClient(config.ApiToken, http);
});

// Мессенджеры, которые предлагает команда /start.
services.AddSingleton<IMessenger, MaxMessenger>();
services.AddSingleton<IMessenger, VkMessenger>();

services.AddSingleton<AccountBridges>();
services.AddSingleton<AccountSetup>();
services.AddHostedService<TelegramBot>();

await builder.Build().RunAsync();
