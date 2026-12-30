using BridgeTelegramToMax.Messengers;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Держит связь с мессенджером: если она оборвалась, подключается снова. После каждой неудачной попытки ждёт вдвое дольше.
/// </summary>
public sealed class ConnectionKeeper(IMessengerClient client, int firstDelaySeconds, ILogger logger)
{
    private const int LongestDelaySeconds = 300;

    private bool _isConnected;

    /// <summary>
    /// Вход выполнен (в том числе после обрыва связи).
    /// </summary>
    public event Action? Connected;

    /// <summary>
    /// Связь была и оборвалась. Параметр: причина.
    /// </summary>
    public event Action<string>? Disconnected;

    /// <summary>
    /// Работает, пока не отменён токен. Если мессенджер не принял данные для входа, бросает
    /// <see cref="MessengerAuthException"/>.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var failedAttempts = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            _isConnected = false;
            var problem = "соединение закрыто сервером";
            try
            {
                await client.StayConnectedAsync(ReportConnected, cancellationToken);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not MessengerAuthException)
            {
                problem = ex.Message;
            }

            logger.LogWarning("Нет связи: {Problem}", problem);
            if (_isConnected)
            {
                failedAttempts = 0;
                Disconnected?.Invoke(problem);
            }

            var delaySeconds = Math.Min(firstDelaySeconds * Math.Pow(2, failedAttempts), LongestDelaySeconds);
            failedAttempts++;
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void ReportConnected()
    {
        _isConnected = true;
        Connected?.Invoke();
    }
}
