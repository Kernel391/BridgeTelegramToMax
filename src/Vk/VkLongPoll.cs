using System.Text.Json;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Vk.Protocol;

namespace BridgeTelegramToMax.Vk;

/// <summary>
/// Получает события чатов. Long Poll это обычный HTTP-запрос, на который сервер отвечает не сразу, а когда что-нибудь
/// произойдёт или пройдёт 25 секунд.
/// </summary>
internal sealed class VkLongPoll
{
    private const int ProtocolVersion = 21;
    private const int WaitSeconds = 25;
    private const int WithAttachmentsAndExtendedEvents = 2 + 8;

    // Коды событий.
    private const int FlagsAdded = 10002;
    private const int NewMessage = 10004;
    private const int MessageChanged = 10005;

    private const int DeletedFlag = 128;

    private readonly VkApi _api;
    private readonly ILogger _logger;
    private LongPollServer? _server;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(WaitSeconds + 15) };

    public VkLongPoll(VkApi api, VkConfig config, ILogger logger)
    {
        _api = api;
        _logger = logger;
        _http.AddBrowserHeaders(config);
    }

    /// <summary>
    /// Узнаёт адрес сервера. С этого момента события не теряются.
    /// </summary>
    public async Task ConnectAsync(CancellationToken cancellationToken)
        => _server = await _api.RequestAsync<LongPollServer>("messages.getLongPollServer", cancellationToken, ("lp_version", ProtocolVersion));

    /// <summary>
    /// Ждёт следующих событий. Возвращает null, если адрес сервера устарел: нужно подключиться снова.
    /// </summary>
    public async Task<List<VkEvent>?> WaitForEventsAsync(CancellationToken cancellationToken)
    {
        var server = _server ?? throw new InvalidOperationException("сначала нужно подключиться");
        var address = server.Server.StartsWith("http") ? server.Server : $"https://{server.Server}";
        var url = $"{address}?act=a_check&key={Uri.EscapeDataString(server.Key)}&ts={server.Ts}"
                  + $"&wait={WaitSeconds}&mode={WithAttachmentsAndExtendedEvents}&version={ProtocolVersion}";

        using var response = await _http.GetAsync(url, cancellationToken);
        var answer = await response.ReadVkJsonAsync<LongPollAnswer>(cancellationToken);
        if (answer.Failed is not null)
        {
            return null;
        }

        _server = server with { Ts = answer.Ts };
        return (answer.Updates ?? []).Select(ReadEvent).OfType<VkEvent>().ToList();
    }

    // Возвращает null для событий, которые мосту не нужны: кто-то печатает, прочитал, вышел в сеть.
    private VkEvent? ReadEvent(List<JsonElement> update)
    {
        try
        {
            long Field(int index) => update[index].GetInt64();

            // Во всех трёх событиях поле 1 это номер сообщения в чате, а поле 2 его флаги.
            return Field(0) switch
            {
                NewMessage => new MessageArrived(MessageId: Field(3)),
                MessageChanged => new MessageEdited(ChatId: Field(3), NumberInChat: Field(1)),
                FlagsAdded when (Field(2) & DeletedFlag) != 0 => new MessageRemoved(ChatId: Field(3), NumberInChat: Field(1)),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException or FormatException)
        {
            _logger.LogWarning("Пропускаю непонятное событие ВК: {Problem}", ex.Message);
            return null;
        }
    }
}
