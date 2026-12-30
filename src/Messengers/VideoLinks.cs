using System.Text.Json;

namespace BridgeTelegramToMax.Messengers;

/// <summary>
/// Мессенджеры присылают ссылки на видео списком по качеству: {"mp4_720": "...", "mp4_480": "..."}.
/// </summary>
public static class VideoLinks
{
    private const string Mp4Prefix = "mp4_";

    /// <summary>
    /// Выбирает лучшее качество. Возвращает null, если ссылок на MP4 нет.
    /// </summary>
    public static string? ChooseBest(IReadOnlyDictionary<string, JsonElement> links)
        => links
            .Where(link => link.Key.StartsWith(Mp4Prefix, StringComparison.OrdinalIgnoreCase) && link.Value.ValueKind == JsonValueKind.String)
            .OrderByDescending(link => int.TryParse(link.Key[Mp4Prefix.Length..], out var quality) ? quality : 0)
            .Select(link => link.Value.GetString())
            .FirstOrDefault();
}
