using System.Text.Json;

namespace BridgeTelegramToMax.Storage;

/// <summary>
/// Хранит объект в JSON-файле. Ошибки только пишет в журнал: мост работает и без файла, но после перезапуска
/// не вспомнит то, что не сохранилось.
/// </summary>
public static class JsonFile
{
    /// <summary>
    /// Читает объект. Если файла нет или он повреждён, возвращает пустой.
    /// </summary>
    public static T Load<T>(string path, ILogger logger)
        where T : new()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T() : new T();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось прочитать {Path}, начинаю с пустого", path);
            return new T();
        }
    }

    public static void Save<T>(string path, T content, ILogger logger)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

            // Сначала пишем во временный файл: если запись оборвётся, прежний файл останется целым.
            var temporaryPath = path + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(content));
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось сохранить {Path}", path);
        }
    }
}
