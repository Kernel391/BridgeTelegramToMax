using System.Text.Json;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Vk.Protocol;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Вход в ВК так же, как это делает браузер: по cookie получает токен на 20 минут, а когда истекают сами cookie,
/// продлевает их.
/// </summary>
internal sealed class VkLogin
{
    /// <summary>
    /// Под этим номером в ВК зарегистрирована его веб-версия.
    /// </summary>
    public const string WebAppId = "6287487";

    private const int MaxRedirects = 5;
    private static readonly TimeSpan RenewBeforeExpiry = TimeSpan.FromMinutes(1);

    private readonly Action<VkCookies> _saveCookies;
    private readonly VkConfig _config;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Cookie дают полный доступ к аккаунту, поэтому заголовок добавляем сами и только к запросам на сайт ВК.
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false });

    private VkCookies _cookies;
    private VkToken? _token;

    public VkLogin(VkCookies cookies, Action<VkCookies> saveCookies, VkConfig config, ILogger logger)
    {
        _cookies = cookies;
        _saveCookies = saveCookies;
        _config = config;
        _logger = logger;
        _http.AddBrowserHeaders(config);
    }

    public long? UserId => _token?.UserId;

    /// <summary>
    /// Возвращает действующий токен. Если ВК больше не узнаёт пользователя, бросает <see cref="MessengerAuthException"/>.
    /// </summary>
    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_token is null || IsExpiring(_token))
            {
                _token = await RequestTokenAsync(cancellationToken) ?? await RenewLoginAsync(cancellationToken);
            }

            return _token.AccessToken;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// ВК не принял этот токен: в следующий раз нужно взять новый.
    /// </summary>
    public void ForgetToken(string token)
    {
        if (_token?.AccessToken == token)
        {
            _token = _token with { Expires = 0 };
        }
    }

    private static bool IsExpiring(VkToken token)
        => DateTimeOffset.FromUnixTimeSeconds(token.Expires) - DateTimeOffset.UtcNow < RenewBeforeExpiry;

    // Возвращает null, если ВК не узнал пользователя по cookie.
    private async Task<VkToken?> RequestTokenAsync(CancellationToken cancellationToken)
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["version"] = "1", ["app_id"] = WebAppId });
        using var response = await SendAsync(HttpMethod.Post, new Uri($"{_config.LoginUrl}/?act=web_token"), form, cancellationToken);
        if (IsRedirect(response))
        {
            return null; // отправляет на страницу входа
        }

        var answer = await response.ReadVkJsonAsync<TokenAnswer>(cancellationToken);
        return answer.Type == "okay" ? answer.Data.Deserialize<VkToken>(VkJson.Options) : null;
    }

    // Открывает страницу, через которую браузер возвращается в аккаунт без пароля. По пути ВК выдаёт новый remixsid.
    private async Task<VkToken> RenewLoginAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Вход истёк, продлеваю");
        var page = new Uri($"{_config.LoginUrl}/?role=fast_return&to=L2ZlZWQ");
        for (var step = 0; step <= MaxRedirects && IsVkSite(page); step++)
        {
            using var response = await SendAsync(HttpMethod.Get, page, content: null, cancellationToken);
            if (!IsRedirect(response) || response.Headers.Location is not { } nextPage)
            {
                break;
            }

            page = new Uri(page, nextPage);
        }

        return await RequestTokenAsync(cancellationToken)
               ?? throw new MessengerAuthException("ВК не узнал вас по cookie. Войдите на vk.ru и скопируйте их заново.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.TryAddWithoutValidation("Cookie", _cookies.ToString());
        var response = await _http.SendAsync(request, cancellationToken);

        var newCookies = _cookies.Update(response);
        if (newCookies != _cookies)
        {
            _cookies = newCookies;
            _saveCookies(newCookies);
        }

        return response;
    }

    private static bool IsRedirect(HttpResponseMessage response) => (int)response.StatusCode is >= 300 and < 400;

    private bool IsVkSite(Uri page)
    {
        var site = new Uri(_config.SiteUrl);
        return page.Scheme == site.Scheme && (page.Host == site.Host || page.Host.EndsWith("." + site.Host));
    }
}
