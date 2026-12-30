using System.Threading.Channels;

namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// Подключённый аккаунт мессенджера: принимает и отправляет сообщения.
/// </summary>
public interface IMessengerClient
{
    /// <summary>
    /// Название мессенджера для людей.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// ID владельца аккаунта. Известен после входа.
    /// </summary>
    long? OwnUserId { get; }

    /// <summary>
    /// Все сообщения аккаунта: новые, исправленные и удалённые, в том числе ваши собственные.
    /// </summary>
    ChannelReader<ChatMessage> Messages { get; }

    /// <summary>
    /// Входит в аккаунт, вызывает <paramref name="reportConnected"/> и работает, пока связь не оборвётся. Снова
    /// подключаться не нужно, это сделает мост. Если мессенджер не принял данные для входа, бросает
    /// <see cref="MessengerAuthException"/>.
    /// </summary>
    Task StayConnectedAsync(Action reportConnected, CancellationToken cancellationToken);

    /// <summary>
    /// Отправляет одно сообщение и возвращает его ID.
    /// </summary>
    Task<long> SendMessageAsync(
        long chatId,
        string text,
        IReadOnlyList<OutgoingAttachment> attachments,
        long? replyToMessageId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Возвращает название чата или null, если его нет.
    /// </summary>
    Task<string?> GetChatTitleAsync(long chatId, CancellationToken cancellationToken);

    /// <summary>
    /// Возвращает имя пользователя или null, если такого нет.
    /// </summary>
    Task<string?> GetUserNameAsync(long userId, CancellationToken cancellationToken);

    /// <summary>
    /// Начинает скачивать файл вложения. Содержимое читается из ответа, его размер и тип есть в заголовках.
    /// </summary>
    Task<HttpResponseMessage> OpenFileAsync(string url, CancellationToken cancellationToken);
}
