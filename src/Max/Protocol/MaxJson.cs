using System.Text.Json;
using System.Text.Json.Serialization;

namespace BridgeTelegramToMax.Max.Protocol;

/// <summary>
/// Правила JSON в протоколе MAX: имена полей с маленькой буквы, пустые поля не отправляются.
/// </summary>
internal static class MaxJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
