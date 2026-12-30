using System.Globalization;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Messengers;
using BridgeTelegramToMax.Vk.Protocol;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Вызывает методы API ВК от имени веб-версии.
/// </summary>
internal sealed class VkApi
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan BusyDelay = TimeSpan.FromSeconds(1);

    // ВК разрешает около трёх запросов в секунду.
    private static readonly TimeSpan RequestInterval = TimeSpan.FromMilliseconds(350);

    private readonly VkLogin _login;
    private readonly VkConfig _config;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTime _nextRequestAt;

    public VkApi(VkLogin login, VkConfig config)
    {
        _login = login;
        _config = config;
        _http.AddBrowserHeaders(config);
    }

    /// <summary>
    /// Вызывает метод. Параметры со значением null не отправляются. Если ВК ответил ошибкой, бросает
    /// <see cref="VkApiException"/>.
    /// </summary>
    public async Task<TResponse> RequestAsync<TResponse>(
        string method,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
        where TResponse : class
    {
        var hasRenewedToken = false;
        for (var attempt = 1; ; attempt++)
        {
            var token = await _login.GetTokenAsync(cancellationToken);
            await WaitForTurnAsync(cancellationToken);
            try
            {
                return await RequestOnceAsync<TResponse>(method, token, parameters, cancellationToken);
            }
            catch (VkApiException ex) when (ex.Code == VkApiException.BadToken)
            {
                if (hasRenewedToken)
                {
                    throw new MessengerAuthException($"ВК не принимает токен: {ex.Message}");
                }

                _login.ForgetToken(token);
                hasRenewedToken = true;
            }
            catch (VkApiException ex) when (ex.Code == VkApiException.TooManyRequests && attempt < MaxAttempts)
            {
                await Task.Delay(BusyDelay, cancellationToken);
            }
        }
    }

    // Выдерживает паузу между запросами, чтобы ВК не отклонял их.
    private async Task WaitForTurnAsync(CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            var pause = _nextRequestAt - DateTime.UtcNow;
            if (pause > TimeSpan.Zero)
            {
                await Task.Delay(pause, cancellationToken);
            }

            _nextRequestAt = DateTime.UtcNow + RequestInterval;
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task<TResponse> RequestOnceAsync<TResponse>(
        string method,
        string token,
        (string Name, object? Value)[] parameters,
        CancellationToken cancellationToken)
        where TResponse : class
    {
        var form = new Dictionary<string, string> { ["access_token"] = token };
        foreach (var (name, value) in parameters.Where(parameter => parameter.Value is not null))
        {
            form[name] = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        }

        var url = $"{_config.ApiUrl}/method/{method}?v={_config.ApiVersion}&client_id={VkLogin.WebAppId}";
        using var response = await _http.PostAsync(url, new FormUrlEncodedContent(form), cancellationToken);
        var answer = await response.ReadVkJsonAsync<VkAnswer<TResponse>>(cancellationToken);
        if (answer.Error is { } error)
        {
            throw new VkApiException(error.ErrorCode, DescribeError(method, error));
        }

        return answer.Response ?? throw new MessengerApiException($"ВК прислал пустой ответ на {method}");
    }

    private static string DescribeError(string method, VkError error) => error.ErrorCode == VkApiException.CaptchaNeeded
        ? "ВК просит ввести капчу. Откройте vk.ru в браузере, отправьте любое сообщение и повторите позже"
        : $"ВК вернул ошибку {error.ErrorCode} на {method}: {error.ErrorMsg}";
}
