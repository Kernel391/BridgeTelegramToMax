namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Cookie, по которым ВК узнаёт пользователя: remixsid это сам вход, а p позволяет продлить его, когда он истечёт.
/// Остальные cookie мосту не нужны.
/// </summary>
internal sealed record VkCookies(string? Remixsid, string? P)
{
    /// <summary>
    /// Читает строку Cookie из браузера: «remixsid=...; p=...; ...». Понимает и одно значение remixsid без имени.
    /// </summary>
    public static VkCookies Parse(string text)
    {
        var cookies = new VkCookies(null, null);
        if (!text.Contains('='))
        {
            return cookies with { Remixsid = text.Trim() };
        }

        const string headerName = "Cookie:";
        var isWholeHeader = text.TrimStart().StartsWith(headerName, StringComparison.OrdinalIgnoreCase);
        var list = isWholeHeader ? text.TrimStart()[headerName.Length..] : text;
        foreach (var cookie in list.Split(';'))
        {
            cookies = cookies.With(cookie);
        }

        return cookies;
    }

    /// <summary>
    /// Учитывает cookie, которые прислал сервер. Заголовок Set-Cookie выглядит так: «remixsid=...; path=/; ...».
    /// </summary>
    public VkCookies Update(HttpResponseMessage response)
    {
        var cookies = this;
        if (response.Headers.TryGetValues("Set-Cookie", out var headers))
        {
            foreach (var header in headers)
            {
                cookies = cookies.With(header.Split(';')[0]);
            }
        }

        return cookies;
    }

    public override string ToString()
        => string.Join("; ", new[] { Remixsid is null ? null : $"remixsid={Remixsid}", P is null ? null : $"p={P}" }.OfType<string>());

    private VkCookies With(string cookie)
    {
        var parts = cookie.Split('=', 2);
        if (parts.Length < 2 || parts[1].Trim() is "" or "DELETED")
        {
            return this;
        }

        return parts[0].Trim() switch
        {
            "remixsid" => this with { Remixsid = parts[1].Trim() },
            "p" => this with { P = parts[1].Trim() },
            _ => this,
        };
    }
}
