using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Узнаёт названия чатов и имена людей и запоминает их, чтобы не спрашивать мессенджер каждый раз.
/// </summary>
public sealed class ChatNames(IMessengerClient client)
{
    private readonly Dictionary<long, ChatInfo> _chats = [];
    private readonly Dictionary<long, string> _userNames = [];

    public async Task<ChatInfo?> FindChatAsync(long chatId, CancellationToken cancellationToken)
    {
        if (!_chats.TryGetValue(chatId, out var chat))
        {
            chat = await client.GetChatAsync(chatId, cancellationToken);
            if (chat is not null)
            {
                _chats[chatId] = chat;
            }
        }

        return chat;
    }

    /// <summary>
    /// Возвращает имя автора сообщения, а для ваших собственных «Я».
    /// </summary>
    public async Task<string?> FindSenderAsync(ChatMessage message, CancellationToken cancellationToken)
    {
        if (message.IsOwn)
        {
            return "Я";
        }

        if (message.SenderId is not { } userId)
        {
            return null;
        }

        if (!_userNames.TryGetValue(userId, out var name))
        {
            name = await client.GetUserNameAsync(userId, cancellationToken);
            if (name is not null)
            {
                _userNames[userId] = name;
            }
        }

        return name;
    }
}
