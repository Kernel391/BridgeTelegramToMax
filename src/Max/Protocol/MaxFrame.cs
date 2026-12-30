using System.Buffers.Binary;
using System.Text.Json;
using BridgeTelegramToMax.Messengers;
using K4os.Compression.LZ4;

namespace BridgeTelegramToMax.Max.Protocol;

/// <summary>
/// Кадр протокола MAX: заголовок из 10 байт и тело в формате MessagePack.
/// Заголовок: версия (1 байт), команда (1), номер запроса (2), номер операции (2), вид сжатия (1), длина тела (3).
/// </summary>
/// <param name="RequestId">Ответ приходит с тем же номером, что и запрос.</param>
public sealed record MaxFrame(int Command, int RequestId, int Opcode, JsonElement Body)
{
    public const int Request = 0;
    public const int Response = 1;
    public const int Error = 3;

    private const byte ProtocolVersion = 10;
    private const int HeaderSize = 10;
    private const int NoCompression = 0;
    private const int ZstdCompression = 255; // любое другое значение кроме нуля означает LZ4
    private const int MaxUnpackedSize = 32 * 1024 * 1024;

    public static byte[] Write(int opcode, int requestId, object body, int command = Request)
    {
        var bodyBytes = MsgPack.Write(body);
        var frame = new byte[HeaderSize + bodyBytes.Length];
        frame[0] = ProtocolVersion;
        frame[1] = (byte)command;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)requestId);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)opcode);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(6), (uint)bodyBytes.Length); // старший байт это вид сжатия: 0
        bodyBytes.CopyTo(frame, HeaderSize);
        return frame;
    }

    /// <summary>
    /// Разбирает кадр. Если он повреждён, бросает <see cref="FormatException"/>.
    /// </summary>
    public static MaxFrame Read(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < HeaderSize)
        {
            throw new FormatException($"кадр короче заголовка: {frame.Length} байт");
        }

        var compression = frame[6];
        var bodyLength = (int)(BinaryPrimitives.ReadUInt32BigEndian(frame[6..]) & 0xffffff);
        var body = frame[HeaderSize..];
        if (body.Length != bodyLength)
        {
            throw new FormatException($"в заголовке длина тела {bodyLength} байт, а пришло {body.Length}");
        }

        return new MaxFrame(
            Command: frame[1],
            RequestId: BinaryPrimitives.ReadUInt16BigEndian(frame[2..]),
            Opcode: BinaryPrimitives.ReadUInt16BigEndian(frame[4..]),
            Body: bodyLength == 0 ? default : MsgPack.Read(Unpack(body, compression)));
    }

    /// <summary>
    /// Читает тело кадра как объект нужного типа.
    /// </summary>
    public T ReadBody<T>()
    {
        try
        {
            return Body.Deserialize<T>(MaxJson.Options) ?? throw new MessengerApiException($"MAX прислал пустой ответ (opcode {Opcode})");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new MessengerApiException($"MAX прислал непонятный ответ (opcode {Opcode}): {ex.Message}");
        }
    }

    /// <summary>
    /// Читает текстовое поле тела или возвращает null, если такого поля нет.
    /// </summary>
    public string? ReadText(string field)
        => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static byte[] Unpack(ReadOnlySpan<byte> body, int compression) => compression switch
    {
        NoCompression => body.ToArray(),
        ZstdCompression => throw new FormatException("сжатие Zstd не поддерживается"),
        _ => UnpackLz4(body),
    };

    // Размер распакованных данных в кадре не указан, поэтому пробуем буферы всё больше и больше.
    private static byte[] UnpackLz4(ReadOnlySpan<byte> body)
    {
        for (var size = Math.Max(body.Length * 4, 256); size <= MaxUnpackedSize; size *= 4)
        {
            var buffer = new byte[size];
            var unpackedLength = LZ4Codec.Decode(body, buffer);
            if (unpackedLength >= 0)
            {
                return buffer[..unpackedLength];
            }
        }

        throw new FormatException("не удалось распаковать LZ4: данные повреждены или слишком велики");
    }
}
