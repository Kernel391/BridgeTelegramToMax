using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Vk.Protocol;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Загружает фото и файлы в ВК и скачивает их оттуда.
/// </summary>
internal sealed class VkFiles
{
    private readonly VkApi _api;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public VkFiles(VkApi api, VkConfig config)
    {
        _api = api;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);
    }

    public async Task<HttpResponseMessage> OpenAsync(string url, CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        return response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Загружает фото или файл и возвращает его обозначение для отправки: «photo1_2_ключ» или «doc1_2_ключ».
    /// </summary>
    public Task<string> UploadAsync(OutgoingAttachment attachment, long chatId, CancellationToken cancellationToken)
        => attachment.IsPhoto
            ? UploadPhotoAsync(attachment, chatId, cancellationToken)
            : UploadDocumentAsync(attachment, chatId, cancellationToken);

    private async Task<string> UploadPhotoAsync(OutgoingAttachment photo, long chatId, CancellationToken cancellationToken)
    {
        var server = await _api.RequestAsync<VkUploadUrl>("photos.getMessagesUploadServer", cancellationToken, ("peer_id", chatId));
        var uploaded = await PostAsync<VkUploadedPhoto>(server.UploadUrl, "photo", photo, cancellationToken);
        if (uploaded.Photo is null or "" or "[]")
        {
            throw new MessengerApiException("ВК не принял фото: возможно, оно слишком маленькое или в неподдерживаемом формате");
        }

        var saved = await _api.RequestAsync<List<VkFileId>>(
            "photos.saveMessagesPhoto",
            cancellationToken,
            ("server", uploaded.Server),
            ("photo", uploaded.Photo),
            ("hash", uploaded.Hash));
        return saved.Count > 0 ? $"photo{saved[0]}" : throw new MessengerApiException("ВК не сохранил фото");
    }

    private async Task<string> UploadDocumentAsync(OutgoingAttachment document, long chatId, CancellationToken cancellationToken)
    {
        var server = await _api.RequestAsync<VkUploadUrl>("docs.getMessagesUploadServer", cancellationToken, ("type", "doc"), ("peer_id", chatId));
        var uploaded = await PostAsync<VkUploadedDocument>(server.UploadUrl, "file", document, cancellationToken);
        if (string.IsNullOrEmpty(uploaded.File))
        {
            throw new MessengerApiException($"ВК не принял файл: {uploaded.Error ?? "причина неизвестна"}");
        }

        var saved = await _api.RequestAsync<VkSavedDocument>("docs.save", cancellationToken, ("file", uploaded.File), ("title", document.FileName));
        return saved.Doc is not null ? $"doc{saved.Doc}" : throw new MessengerApiException("ВК не сохранил файл");
    }

    private async Task<TResponse> PostAsync<TResponse>(string? url, string fieldName, OutgoingAttachment file, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(url))
        {
            throw new MessengerApiException("ВК не выдал адрес для загрузки");
        }

        var content = new ByteArrayContent(file.Content);
        content.Headers.TryAddWithoutValidation("Content-Type", file.ContentType);

        // Русское имя некоторые серверы ВК не понимают, поэтому загружаем под простым. Настоящее имя получает docs.save.
        var simpleName = "upload" + Path.GetExtension(file.FileName);
        using var form = new MultipartFormDataContent { { content, fieldName, simpleName.All(char.IsAscii) ? simpleName : "upload" } };
        using var response = await _http.PostAsync(url, form, cancellationToken);
        return await response.ReadVkJsonAsync<TResponse>(cancellationToken);
    }
}
