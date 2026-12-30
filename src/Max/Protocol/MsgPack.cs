using System.Buffers;
using System.Text.Json;
using MessagePack;

namespace BridgeTelegramToMax.Max.Protocol;

/// <summary>
/// Переводит MessagePack в JSON и обратно: с JSON удобно работать, а MAX общается в MessagePack.
/// </summary>
public static class MsgPack
{
    // Так MAX присылает ID и время: внутри расширения лежит обычное целое число.
    private const sbyte NumberExtension = 1;

    /// <summary>
    /// Записывает любой объект. Правила имён полей см. в <see cref="MaxJson"/>.
    /// </summary>
    public static byte[] Write(object value)
    {
        var writer = new MessagePackWriter();
        try
        {
            WriteValue(ref writer, JsonSerializer.SerializeToElement(value, value.GetType(), MaxJson.Options));
            return writer.ToArray();
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>
    /// Читает MessagePack. Если данные повреждены, бросает <see cref="FormatException"/>.
    /// </summary>
    public static JsonElement Read(byte[] data)
    {
        var reader = new MessagePackReader(data);
        try
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                ReadValue(ref reader, json);
            }

            return JsonElement.Parse(buffer.WrittenSpan);
        }
        catch (Exception ex) when (ex is MessagePackSerializationException or EndOfStreamException or JsonException or InvalidOperationException)
        {
            throw new FormatException($"MessagePack: {ex.Message}", ex);
        }
        finally
        {
            reader.Dispose();
        }
    }

    private static void WriteValue(ref MessagePackWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.True or JsonValueKind.False:
                writer.WriteBoolean(value.GetBoolean());
                break;

            case JsonValueKind.String:
                writer.WriteString(value.GetString());
                break;

            case JsonValueKind.Number when value.TryGetInt64(out var integer):
                writer.WriteInt64(integer);
                break;

            case JsonValueKind.Number:
                writer.WriteDouble(value.GetDouble());
                break;

            case JsonValueKind.Array:
                writer.WriteArrayHeader(value.GetArrayLength());
                foreach (var item in value.EnumerateArray())
                {
                    WriteValue(ref writer, item);
                }

                break;

            case JsonValueKind.Object:
                writer.WriteMapHeader(value.GetPropertyCount());
                foreach (var property in value.EnumerateObject())
                {
                    writer.WriteString(property.Name);
                    WriteValue(ref writer, property.Value);
                }

                break;

            default:
                writer.WriteNil();
                break;
        }
    }

    private static void ReadValue(ref MessagePackReader reader, Utf8JsonWriter json)
    {
        switch (reader.NextMessagePackType)
        {
            case MessagePackType.Nil:
                reader.TryReadNil();
                json.WriteNullValue();
                break;

            case MessagePackType.Boolean:
                json.WriteBooleanValue(reader.ReadBoolean());
                break;

            case MessagePackType.Integer:
                json.WriteRawValue(ReadInteger(ref reader));
                break;

            case MessagePackType.Float:
                var number = reader.ReadDouble();
                if (double.IsFinite(number))
                {
                    json.WriteNumberValue(number);
                }
                else
                {
                    json.WriteNullValue();
                }

                break;

            case MessagePackType.String:
                json.WriteStringValue(reader.ReadString());
                break;

            case MessagePackType.Binary:
                json.WriteBase64StringValue(reader.ReadBinary());
                break;

            case MessagePackType.Array:
                json.WriteStartArray();
                for (var left = reader.ReadArrayHeader(); left > 0; left--)
                {
                    ReadValue(ref reader, json);
                }

                json.WriteEndArray();
                break;

            case MessagePackType.Map:
                json.WriteStartObject();
                for (var left = reader.ReadMapHeader(); left > 0; left--)
                {
                    json.WritePropertyName(ReadKey(ref reader));
                    ReadValue(ref reader, json);
                }

                json.WriteEndObject();
                break;

            case MessagePackType.Extension:
                var (extensionType, length) = reader.ReadExtHeader();
                if (extensionType == NumberExtension)
                {
                    json.WriteRawValue(ReadInteger(ref reader));
                }
                else
                {
                    json.WriteBase64StringValue(reader.ReadRaw(length));
                }

                break;

            default:
                throw new FormatException($"MessagePack: неизвестный тип {reader.NextMessagePackType}");
        }
    }

    // В JSON ключ всегда строка, а MAX иногда присылает ключом число.
    private static string ReadKey(ref MessagePackReader reader)
    {
        if (reader.NextMessagePackType == MessagePackType.String)
        {
            return reader.ReadString()!;
        }

        reader.TryReadExtHeader(NumberExtension, out _); // если число лежит в расширении, пропускаем его заголовок
        return ReadInteger(ref reader);
    }

    // Целое число возвращаем текстом: так помещаются и отрицательные числа, и самые большие положительные.
    private static string ReadInteger(ref MessagePackReader reader)
    {
        var isBiggest = reader.TryPeek(out var code) && code == MessagePackCode.UInt64;
        return isBiggest ? reader.ReadUInt64().ToString() : reader.ReadInt64().ToString();
    }
}
