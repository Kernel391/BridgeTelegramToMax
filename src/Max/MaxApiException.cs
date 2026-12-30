namespace BridgeTelegramToMax.Max;

/// <summary>
/// MAX ответил ошибкой или прислал то, что мы не понимаем.
/// </summary>
public sealed class MaxApiException(string message) : Exception(message);
