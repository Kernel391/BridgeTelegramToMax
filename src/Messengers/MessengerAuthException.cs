namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// Мессенджер не принял данные для входа. Повторять вход с ними бессмысленно.
/// </summary>
public sealed class MessengerAuthException(string message) : Exception(message);
