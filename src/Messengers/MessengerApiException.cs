namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// Мессенджер ответил ошибкой или прислал то, что мы не понимаем.
/// </summary>
public class MessengerApiException(string message) : Exception(message);
