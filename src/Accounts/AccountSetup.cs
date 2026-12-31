using System.Collections.Concurrent;
using BridgeTelegramToMax.Messengers;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace BridgeTelegramToMax.Accounts;

/// <summary>
/// Разговор с администратором в General: команда /start, выбор мессенджера, вопросы о данных для входа, подключение.
/// </summary>
public sealed class AccountSetup(ITelegramBotClient bot, AccountBridges bridges, IEnumerable<IMessenger> messengers, ILogger<AccountSetup> logger)
{
    // Кнопка «Ничего не менять». Остальные кнопки присылают ID мессенджера.
    private const string KeepButton = "keep";

    private sealed record UnfinishedSetup(long AdminId, IMessenger? Messenger, IReadOnlyList<string> Answers);

    private readonly ConcurrentDictionary<long, UnfinishedSetup> _setupByGroup = new();

    /// <summary>
    /// Команда /start: предлагает выбрать мессенджер.
    /// </summary>
    public async Task BeginAsync(Message command, CancellationToken cancellationToken)
    {
        if (await FindObstacleAsync(command, cancellationToken) is { } obstacle)
        {
            await SayAsync(command.Chat, $"❌ {obstacle}", cancellationToken);
            return;
        }

        _setupByGroup[command.Chat.Id] = new UnfinishedSetup(command.From!.Id, Messenger: null, Answers: []);

        var buttons = messengers.Select(messenger => InlineKeyboardButton.WithCallbackData(messenger.Name, messenger.Id)).ToList();
        var question = "Какой мессенджер подключить к этой группе?";
        if (bridges.Find(command.Chat.Id) is { } bridge)
        {
            question = $"К этой группе уже подключён {bridge.Messenger.Name}. Чтобы войти заново или заменить аккаунт, выберите мессенджер.";
            buttons.Add(InlineKeyboardButton.WithCallbackData("Ничего не менять", KeepButton));
        }

        await bot.SendMessage(
            command.Chat,
            question,
            replyMarkup: new InlineKeyboardMarkup(buttons.Select(button => new[] { button })),
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Нажата кнопка под вопросом о мессенджере.
    /// </summary>
    public async Task HandleClickAsync(CallbackQuery click, CancellationToken cancellationToken)
    {
        var group = click.Message!.Chat;
        var setup = _setupByGroup.GetValueOrDefault(group.Id);
        var refusal = setup switch
        {
            null => "Настройка уже завершена или устарела. Отправьте /start ещё раз.",
            _ when setup.AdminId != click.From.Id => "Настройку начал другой администратор.",
            { Messenger: not null } => "Мессенджер уже выбран. Чтобы выбрать другой, отправьте /start ещё раз.",
            _ => null,
        };
        await bot.AnswerCallbackQuery(click.Id, refusal, cancellationToken: cancellationToken);
        if (refusal is not null)
        {
            return;
        }

        if (click.Data == KeepButton)
        {
            _setupByGroup.TryRemove(group.Id, out _);
            await ReplaceButtonsAsync(click.Message, "Всё осталось как было.", cancellationToken);
        }
        else if (messengers.FirstOrDefault(messenger => messenger.Id == click.Data) is { } messenger)
        {
            _setupByGroup[group.Id] = setup! with { Messenger = messenger };
            await ReplaceButtonsAsync(click.Message, $"Подключение аккаунта {messenger.Name} к этой группе.", cancellationToken);
            await SayAsync(group, messenger.SetupQuestions[0].Text, cancellationToken);
        }
    }

    /// <summary>
    /// Сообщение в General: если это ответ на вопрос настройки, задаёт следующий вопрос, а после последнего подключает
    /// аккаунт.
    /// </summary>
    public async Task HandleAnswerAsync(Message answer, CancellationToken cancellationToken)
    {
        var group = answer.Chat;
        if (answer.Text is null
            || _setupByGroup.GetValueOrDefault(group.Id) is not { Messenger: { } messenger } setup
            || setup.AdminId != answer.From!.Id)
        {
            return;
        }

        await TryDeleteAsync(answer, cancellationToken);

        List<string> answers = [.. setup.Answers, answer.Text.Trim()];
        var questions = messenger.SetupQuestions;
        if (answers.Count < questions.Count)
        {
            _setupByGroup[group.Id] = setup with { Answers = answers };
            await SayAsync(group, questions[answers.Count].Text, cancellationToken);
            return;
        }

        _setupByGroup.TryRemove(group.Id, out _);
        await SayAsync(group, $"Подключаюсь к {messenger.Name}…", cancellationToken);

        var account = new Account { GroupId = group.Id, GroupTitle = group.Title, MessengerId = messenger.Id };
        foreach (var (question, text) in questions.Zip(answers))
        {
            account.Credentials[question.AnswerName] = text;
        }

        _ = ConnectAsync(account, messenger, group); // не ждём: вход может занять до 30 секунд, а бот должен отвечать
    }

    private async Task ConnectAsync(Account account, IMessenger messenger, Chat group)
    {
        string? problem;
        try
        {
            problem = await bridges.ConnectAsync(account, messenger);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Группа «{GroupTitle}» ({GroupId}): ошибка при подключении {Messenger}", group.Title, group.Id, messenger.Name);
            problem = ex.Message;
        }

        // Об успехе сообщает сам мост.
        if (problem is not null)
        {
            logger.LogWarning("Группа «{GroupTitle}» ({GroupId}): {Messenger} не подключён: {Problem}", group.Title, group.Id, messenger.Name, problem);
            await SayAsync(group, $"❌ Не удалось подключиться: {problem}\nПодключение не сохранено, повторите /start.", CancellationToken.None);
        }
    }

    // Возвращает причину, по которой настройку начать нельзя, или null, если всё в порядке.
    private async Task<string?> FindObstacleAsync(Message command, CancellationToken cancellationToken)
    {
        if (command.Chat.Type != ChatType.Supergroup)
        {
            return "Команду нужно выполнять в группе с включёнными темами (Topics).";
        }

        if (command.SenderChat is not null)
        {
            return "На время настройки отключите анонимность: бот должен видеть, кто её проводит.";
        }

        var group = await bot.GetChat(command.Chat, cancellationToken);
        if (!group.IsForum)
        {
            return $"В группе «{group.Title}» не включены темы (Topics).";
        }

        var user = await bot.GetChatMember(group, command.From!.Id, cancellationToken);
        if (user is not (ChatMemberOwner or ChatMemberAdministrator))
        {
            return "Подключать аккаунт могут только администраторы группы.";
        }

        var me = await bot.GetMe(cancellationToken);
        var botMember = await bot.GetChatMember(group, me.Id, cancellationToken);
        return botMember is ChatMemberAdministrator { CanManageTopics: true }
            ? null
            : $"Бот @{me.Username} должен быть администратором группы с правом «Управление темами».";
    }

    // Удаляет сообщение с секретом. Если у бота нет такого права, настройка всё равно продолжается.
    private async Task TryDeleteAsync(Message message, CancellationToken cancellationToken)
    {
        try
        {
            await bot.DeleteMessage(message.Chat, message.MessageId, cancellationToken);
        }
        catch (ApiRequestException)
        {
        }
    }

    // Новый текст без клавиатуры убирает кнопки.
    private Task ReplaceButtonsAsync(Message message, string text, CancellationToken cancellationToken)
        => bot.EditMessageText(message.Chat, message.MessageId, text, cancellationToken: cancellationToken);

    private Task SayAsync(Chat group, string text, CancellationToken cancellationToken)
        => bot.SendMessage(group, text, cancellationToken: cancellationToken);
}
