using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BridgeTelegramToMax.Max.Protocol;

/// <summary>
/// Читает строку, даже если сервер прислал её числом (например, номер телефона).
/// </summary>
internal sealed class NumberOrStringConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String => reader.GetString(),
        JsonTokenType.Number => reader.GetDecimal().ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
