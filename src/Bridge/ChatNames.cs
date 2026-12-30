using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Узнаёт названия чатов и имена людей и запоминает их, чтобы не спрашивать мессенджер каждый раз. Если мессенджер
/// ответил ошибкой, имени не будет, но само сообщение всё равно дойдёт.
/// </summary>
public sealed class ChatNames(IMessengerClient client, ILogger logger)
{
    private readonly Dictionary<long, string?> _chatTitles = [];
    private readonly Dictionary<long, string?> _userNames = [];

    public bool IsOwn(ChatMessage message) => message.SenderId is not null && message.SenderId == client.OwnUserId;

    public Task<string?> FindChatTitleAsync(long chatId, CancellationToken cancellationToken)
        => FindAsync(_chatTitles, chatId, () => client.GetChatTitleAsync(chatId, cancellationToken));

    /// <summary>
    /// Возвращает имя автора сообщения, а для ваших собственных «Я».
    /// </summary>
    public async Task<string?> FindSenderAsync(ChatMessage message, CancellationToken cancellationToken)
    {
        if (IsOwn(message))
        {
            return "Я";
        }

        if (message.SenderId is not { } userId)
        {
            return null;
        }

        return await FindAsync(_userNames, userId, () => client.GetUserNameAsync(userId, cancellationToken));
    }

    // Запоминаем и ответ «имени нет»: например, у личного чата MAX не бывает названия.
    private async Task<string?> FindAsync(Dictionary<long, string?> known, long id, Func<Task<string?>> request)
    {
        if (known.TryGetValue(id, out var name))
        {
            return name;
        }

        try
        {
            return known[id] = await request();
        }
        catch (MessengerApiException ex)
        {
            logger.LogWarning("Не удалось узнать название или имя: {Problem}", ex.Message);
            return null;
        }
    }
}
