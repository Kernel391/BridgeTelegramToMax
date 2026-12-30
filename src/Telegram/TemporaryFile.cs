namespace BridgeTelegramToMax.Telegram;

/// <summary>
/// Файл, скачанный на диск на время пересылки. Удаляется вместе с объектом.
/// </summary>
/// <param name="Name">Имя, под которым файл увидят в Telegram.</param>
public sealed record TemporaryFile(string Path, string Name) : IDisposable
{
    public long Size => new FileInfo(Path).Length;

    public static async Task<TemporaryFile> SaveAsync(HttpContent content, string name, CancellationToken cancellationToken)
    {
        var file = new TemporaryFile(System.IO.Path.GetTempFileName(), name);
        try
        {
            await using var stream = File.Create(file.Path);
            await content.CopyToAsync(stream, cancellationToken);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public Stream Open() => File.OpenRead(Path);

    public void Dispose() => File.Delete(Path);
}
