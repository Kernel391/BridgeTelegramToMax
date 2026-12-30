using System.Collections.Concurrent;
using BridgeTelegramToMax.Bridge;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Storage;
using Microsoft.Extensions.Options;
using Telegram.Bot;

namespace BridgeTelegramToMax.Accounts;

/// <summary>
/// Все работающие мосты: у каждой группы Telegram свой аккаунт и свой мост. Аккаунты хранятся в файле accounts.json.
/// </summary>
public sealed class AccountBridges(
    ITelegramBotClient bot,
    IEnumerable<IMessenger> messengers,
    IOptions<TelegramConfig> telegramConfig,
    IOptions<BridgeConfig> bridgeConfig,
    ILoggerFactory loggerFactory)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    private readonly ILogger _logger = loggerFactory.CreateLogger<AccountBridges>();
    private readonly string _accountsFile = Path.Combine(telegramConfig.Value.StatePath, "accounts.json");
    private readonly ConcurrentDictionary<long, AccountBridge> _bridgeByGroup = new();
    private readonly Lock _saveLock = new();

    public AccountBridge? Find(long groupId) => _bridgeByGroup.GetValueOrDefault(groupId);

    public void StartSaved()
    {
        foreach (var account in JsonFile.Load<List<Account>>(_accountsFile, _logger))
        {
            if (messengers.FirstOrDefault(messenger => messenger.Id == account.MessengerId) is { } messenger)
            {
                _bridgeByGroup[account.GroupId] = Start(account, messenger);
            }
            else
            {
                _logger.LogError("Группа «{GroupTitle}» ({GroupId}): мессенджер «{MessengerId}» не поддерживается", account.GroupTitle, account.GroupId, account.MessengerId);
            }
        }
    }

    /// <summary>
    /// Подключает аккаунт к группе вместо прежнего. Если войти не удалось, возвращает причину, а прежний аккаунт
    /// продолжает работать.
    /// </summary>
    public async Task<string?> ConnectAsync(Account account, IMessenger messenger)
    {
        // Пока новый вход не удался, прежний аккаунт остаётся в списке: иначе он пропал бы из файла.
        var previous = Find(account.GroupId);
        if (previous is not null)
        {
            await previous.StopAsync();

            // У того же мессенджера сохраняем темы. У другого чаты свои, даже если их ID совпадают.
            if (previous.Messenger == messenger)
            {
                account.Id = previous.Account.Id;
            }
        }

        var bridge = Start(account, messenger);
        var problem = await bridge.WaitForLoginAsync(ConnectTimeout);
        if (problem is null)
        {
            _bridgeByGroup[account.GroupId] = bridge;
            Save();
            return null;
        }

        await bridge.StopAsync();
        if (previous is not null)
        {
            _bridgeByGroup[account.GroupId] = Start(previous.Account, previous.Messenger);
        }

        return problem;
    }

    public Task StopAllAsync() => Task.WhenAll(_bridgeByGroup.Values.Select(bridge => bridge.StopAsync()));

    private AccountBridge Start(Account account, IMessenger messenger)
    {
        var bridge = new AccountBridge(account, messenger, bot, telegramConfig.Value, bridgeConfig.Value, Save, loggerFactory);
        bridge.Start();
        return bridge;
    }

    private void Save()
    {
        lock (_saveLock)
        {
            JsonFile.Save(_accountsFile, _bridgeByGroup.Values.Select(bridge => bridge.Account), _logger);
        }
    }
}
