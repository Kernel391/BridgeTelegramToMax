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
    /// Все сообщения аккаунта: новые, исправленные и удалённые, в том числе ваши собственные.
    /// </summary>
    ChannelReader<ChatMessage> Messages { get; }

    /// <summary>
    /// Вход выполнен (в том числе после обрыва связи).
    /// </summary>
    event Action? Connected;

    /// <summary>
    /// Связь оборвалась. Параметр: причина.
    /// </summary>
    event Action<string>? Disconnected;

    /// <summary>
    /// Держит связь и восстанавливает её после обрывов, пока не отменён токен. Если мессенджер не принял данные для
    /// входа, бросает <see cref="MessengerAuthException"/>.
    /// </summary>
    Task RunAsync(CancellationToken cancellationToken);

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
    /// Возвращает чат или null, если такого нет.
    /// </summary>
    Task<ChatInfo?> GetChatAsync(long chatId, CancellationToken cancellationToken);

    /// <summary>
    /// Возвращает имя пользователя или null, если такого нет.
    /// </summary>
    Task<string?> GetUserNameAsync(long userId, CancellationToken cancellationToken);

    /// <summary>
    /// Начинает скачивать файл вложения. Содержимое читается из ответа, его размер и тип есть в заголовках.
    /// </summary>
    Task<HttpResponseMessage> OpenFileAsync(string url, CancellationToken cancellationToken);
}
