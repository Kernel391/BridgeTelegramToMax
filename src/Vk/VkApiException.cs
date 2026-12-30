using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// ВК ответил на запрос ошибкой.
/// </summary>
internal sealed class VkApiException(int code, string message) : MessengerApiException(message)
{
    public const int BadToken = 5;
    public const int TooManyRequests = 6;
    public const int CaptchaNeeded = 14;

    public int Code => code;
}
