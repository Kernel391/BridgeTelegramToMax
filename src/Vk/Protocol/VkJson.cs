using System.Text.Json;

namespace BridgeTelegramToMax.Vk.Protocol;

/// <summary>
/// Правила JSON в API ВК: имена полей вида access_token.
/// </summary>
internal static class VkJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };
}
