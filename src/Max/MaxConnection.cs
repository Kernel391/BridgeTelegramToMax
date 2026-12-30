using System.Collections.Concurrent;
using System.Net.WebSockets;
using BridgeTelegramToMax.Configuration;
using BridgeTelegramToMax.Max.Protocol;
using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Max;

/// <summary>
/// Одно соединение с сервером MAX: отправляет запросы, находит ответы на них и передаёт дальше уведомления сервера.
/// После обрыва не восстанавливается: для новой попытки нужно новое соединение.
/// </summary>
internal sealed class MaxConnection(
    MaxConfig config,
    Func<MaxConnection, MaxFrame, Task> handleNotification,
    ILogger logger,
    CancellationToken stopping) : IAsyncDisposable
{
    public const string WebsiteUrl = "https://web.max.ru";

    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(20);

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _closing = CancellationTokenSource.CreateLinkedTokenSource(stopping);
    private readonly SemaphoreSlim _sendLock = new(1, 1); // сокет не умеет отправлять два кадра одновременно
    private readonly ConcurrentDictionary<int, TaskCompletionSource<MaxFrame>> _waitingRequests = new();
    private int _lastRequestId;
    private DateTime _lastFrameAt = DateTime.UtcNow;
    private Task _receiving = Task.CompletedTask;
    private Task _pinging = Task.CompletedTask;

    public async Task OpenAsync()
    {
        _socket.Options.SetRequestHeader("Origin", WebsiteUrl);
        _socket.Options.SetRequestHeader("User-Agent", config.UserAgent);
        _socket.Options.KeepAliveInterval = KeepAliveInterval;
        _socket.Options.KeepAliveTimeout = KeepAliveInterval;
        await _socket.ConnectAsync(new Uri(config.WebSocketUrl), _closing.Token);

        _receiving = ReceiveAsync();
        _pinging = PingAsync();
    }

    /// <summary>
    /// Ждёт конца соединения. Если оно оборвалось из-за ошибки, бросает её.
    /// </summary>
    public async Task WaitUntilClosedAsync() => await await Task.WhenAny(_receiving, _pinging);

    /// <summary>
    /// Отправляет запрос и ждёт ответ. Если MAX ответил ошибкой, бросает <see cref="MessengerApiException"/>.
    /// </summary>
    public async Task<TResponse> RequestAsync<TResponse>(int opcode, object body, CancellationToken cancellationToken)
        => (await RequestAsync(opcode, body, cancellationToken)).ReadBody<TResponse>();

    /// <inheritdoc cref="RequestAsync{TResponse}"/>
    public async Task<MaxFrame> RequestAsync(int opcode, object body, CancellationToken cancellationToken)
    {
        var requestId = CreateRequestId();
        var waitingRequest = new TaskCompletionSource<MaxFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waitingRequests[requestId] = waitingRequest;
        try
        {
            await SendAsync(MaxFrame.Write(opcode, requestId, body), cancellationToken);
            var response = await waitingRequest.Task.WaitAsync(ResponseTimeout, cancellationToken);
            ThrowIfError(response);
            return response;
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"MAX не ответил за {ResponseTimeout.TotalSeconds} с (opcode {opcode})");
        }
        finally
        {
            _waitingRequests.TryRemove(requestId, out _);
        }
    }

    /// <summary>
    /// Подтверждает серверу, что уведомление получено.
    /// </summary>
    public Task ConfirmAsync(MaxFrame notification, object body)
        => SendAsync(MaxFrame.Write(notification.Opcode, notification.RequestId, body, MaxFrame.Response), _closing.Token);

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync();
        await Task.WhenAll(_receiving, _pinging).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _socket.Dispose();
        _closing.Dispose();
    }

    private async Task ReceiveAsync()
    {
        Exception closeReason = new IOException("соединение закрыто сервером");
        try
        {
            while (await ReceiveFrameAsync() is { } frameBytes)
            {
                _lastFrameAt = DateTime.UtcNow;
                await HandleFrameAsync(frameBytes);
            }
        }
        catch (Exception ex)
        {
            closeReason = ex;
            throw;
        }
        finally
        {
            foreach (var request in _waitingRequests.Values)
            {
                request.TrySetException(closeReason);
            }
        }
    }

    // Возвращает null, если сервер закрыл соединение.
    private async Task<byte[]?> ReceiveFrameAsync()
    {
        var buffer = new byte[16 * 1024];
        using var frame = new MemoryStream();
        while (true)
        {
            var part = await _socket.ReceiveAsync(buffer, _closing.Token);
            if (part.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            frame.Write(buffer, 0, part.Count);
            if (part.EndOfMessage)
            {
                return frame.ToArray();
            }
        }
    }

    // Непонятный кадр пропускаем: из-за него не стоит рвать связь.
    private async Task HandleFrameAsync(byte[] frameBytes)
    {
        try
        {
            var frame = MaxFrame.Read(frameBytes);
            if (frame.Command == MaxFrame.Request)
            {
                await handleNotification(this, frame);
            }
            else if (_waitingRequests.TryGetValue(frame.RequestId, out var waitingRequest))
            {
                waitingRequest.TrySetResult(frame);
            }
        }
        catch (Exception ex) when (ex is FormatException or MessengerApiException)
        {
            logger.LogWarning("Пропускаю непонятный кадр MAX ({Length} байт): {Problem}", frameBytes.Length, ex.Message);
        }
    }

    private async Task PingAsync()
    {
        var interval = TimeSpan.FromSeconds(config.PingIntervalSeconds);
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(_closing.Token))
        {
            var silence = DateTime.UtcNow - _lastFrameAt;
            if (silence > interval * 3)
            {
                throw new TimeoutException($"MAX ничего не присылает уже {silence.TotalSeconds:0} с");
            }

            await SendAsync(MaxFrame.Write(MaxOpcode.Ping, CreateRequestId(), new PingRequest(Interactive: true)), _closing.Token);
        }
    }

    private async Task SendAsync(byte[] frame, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            await _socket.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    // В кадре на номер запроса отведено 2 байта, поэтому после 65535 счёт идёт сначала.
    private int CreateRequestId() => Interlocked.Increment(ref _lastRequestId) & 0xffff;

    private static void ThrowIfError(MaxFrame response)
    {
        var errorCode = response.ReadText("error");
        if (response.Command == MaxFrame.Error || errorCode is not null)
        {
            throw new MessengerApiException($"MAX вернул ошибку на opcode {response.Opcode}: {errorCode} {response.ReadText("message")}".TrimEnd());
        }
    }
}
