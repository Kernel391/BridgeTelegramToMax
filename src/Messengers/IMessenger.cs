using BridgeTelegramToMax.Accounts;

namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// Мессенджер, который можно подключить командой /start. Чтобы добавить новый, реализуйте этот интерфейс и
/// <see cref="IMessengerClient"/> и зарегистрируйте мессенджер в Program.cs.
/// </summary>
public interface IMessenger
{
    /// <summary>
    /// Постоянный идентификатор, например max. Сохраняется вместе с аккаунтом.
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Название для людей, например MAX.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Что спросить у пользователя, чтобы войти в его аккаунт.
    /// </summary>
    IReadOnlyList<SetupQuestion> SetupQuestions { get; }

    IMessengerClient CreateClient(Account account);
}

/// <summary>
/// Вопрос настройки. Ответ сохраняется в <see cref="Account.Credentials"/> под именем <paramref name="AnswerName"/>.
/// </summary>
public sealed record SetupQuestion(string AnswerName, string Text);
