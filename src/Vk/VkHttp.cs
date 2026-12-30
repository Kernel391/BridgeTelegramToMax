using System.Net.Http.Json;
using System.Text.Json;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Vk.Protocol;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Общее для всех HTTP-запросов к ВК.
/// </summary>
internal static class VkHttp
{
    /// <summary>
    /// Добавляет заголовки, с которыми запросы отправляет сама веб-версия ВК.
    /// </summary>
    public static void AddBrowserHeaders(this HttpClient http, VkConfig config)
    {
        http.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);
        http.DefaultRequestHeaders.Add("Origin", config.SiteUrl);
        http.DefaultRequestHeaders.Add("Referer", config.SiteUrl + "/");
    }

    /// <summary>
    /// Читает ответ в формате JSON. Если это не он, бросает <see cref="MessengerApiException"/>.
    /// </summary>
    public static async Task<T> ReadVkJsonAsync<T>(this HttpResponseMessage response, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(VkJson.Options, cancellationToken)
                   ?? throw new MessengerApiException("ВК прислал пустой ответ");
        }
        catch (JsonException ex)
        {
            throw new MessengerApiException($"ВК прислал непонятный ответ: {ex.Message}");
        }
    }
}
