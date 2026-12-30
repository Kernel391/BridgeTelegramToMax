using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Max.Protocol;
using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Max;

/// <summary>
/// Загружает фото и файлы на сервер MAX и скачивает их оттуда.
/// </summary>
internal sealed class MaxFiles
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private readonly TimeSpan _processingTimeout;
    private readonly ConcurrentDictionary<long, TaskCompletionSource> _filesInProcessing = new();

    public MaxFiles(MaxConfig config)
    {
        _processingTimeout = TimeSpan.FromSeconds(config.FileProcessingTimeoutSeconds);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);
        _http.DefaultRequestHeaders.Add("Origin", MaxConnection.WebsiteUrl);
    }

    public async Task<HttpResponseMessage> OpenAsync(string url, CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        return response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Загружает фото и возвращает токен, по которому его можно прикрепить к сообщению.
    /// </summary>
    public async Task<string> UploadPhotoAsync(MaxConnection connection, OutgoingAttachment photo, CancellationToken cancellationToken)
    {
        var upload = await connection.RequestAsync<PhotoUploadUrlResponse>(MaxOpcode.GetPhotoUploadUrl, new UploadUrlRequest(Count: 1), cancellationToken);

        var content = new ByteArrayContent(photo.Content);
        content.Headers.ContentType = new MediaTypeHeaderValue(photo.ContentType);
        using var form = new MultipartFormDataContent { { content, "file", photo.FileName } };
        using var response = await PostAsync(upload.Url, form, cancellationToken);

        try
        {
            var uploaded = await response.Content.ReadFromJsonAsync<PhotoUploadedResponse>(MaxJson.Options, cancellationToken);
            return uploaded?.Photos?.Values.FirstOrDefault()?.Token ?? throw new MessengerApiException("MAX не вернул токен загруженного фото");
        }
        catch (JsonException ex)
        {
            throw new MessengerApiException($"MAX прислал непонятный ответ на загрузку фото: {ex.Message}");
        }
    }

    /// <summary>
    /// Загружает файл, ждёт, пока MAX его обработает, и возвращает ID, по которому его можно прикрепить к сообщению.
    /// </summary>
    public async Task<long> UploadFileAsync(MaxConnection connection, OutgoingAttachment file, CancellationToken cancellationToken)
    {
        var response = await connection.RequestAsync<FileUploadUrlResponse>(MaxOpcode.GetFileUploadUrl, new UploadUrlRequest(Count: 1), cancellationToken);
        var upload = response.Info?.FirstOrDefault() ?? throw new MessengerApiException("MAX не выдал адрес для загрузки файла");

        // Начинаем ждать до загрузки: уведомление о готовности приходит почти сразу после неё.
        var processing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _filesInProcessing[upload.FileId] = processing;
        try
        {
            using var content = CreateFileContent(file);
            using var _ = await PostAsync(upload.Url, content, cancellationToken);
            await processing.Task.WaitAsync(_processingTimeout, cancellationToken);
            return upload.FileId;
        }
        catch (TimeoutException)
        {
            throw new MessengerApiException($"MAX не обработал файл за {_processingTimeout.TotalSeconds} с");
        }
        finally
        {
            _filesInProcessing.TryRemove(upload.FileId, out _);
        }
    }

    /// <summary>
    /// MAX сообщил, что обработал загруженный файл.
    /// </summary>
    public void MarkReady(long fileId)
    {
        if (_filesInProcessing.TryGetValue(fileId, out var processing))
        {
            processing.TrySetResult();
        }
    }

    // Файл, в отличие от фото, отправляется без формы, а его имя и размер передаются в заголовках.
    private static ByteArrayContent CreateFileContent(OutgoingAttachment file)
    {
        var size = file.Content.Length;
        var content = new ByteArrayContent(file.Content);
        content.Headers.TryAddWithoutValidation("Content-Type", file.ContentType);
        content.Headers.TryAddWithoutValidation("Content-Disposition", $"attachment; filename={Uri.EscapeDataString(file.FileName)}");
        if (size > 0)
        {
            content.Headers.ContentRange = new ContentRangeHeaderValue(0, size - 1, size);
        }

        return content;
    }

    private async Task<HttpResponseMessage> PostAsync(string? url, HttpContent content, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(url))
        {
            throw new MessengerApiException("MAX не выдал адрес для загрузки");
        }

        var response = await _http.PostAsync(url, content, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var answer = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new MessengerApiException($"MAX не принял файл: {(int)response.StatusCode} {answer}");
        }
    }
}
