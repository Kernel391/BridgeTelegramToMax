using System.Threading.Channels;
using BridgeTelegramToMax.Telegram;

namespace BridgeTelegramToMax.Bridge;

/// <summary>
/// Служебные сообщения моста в теме General: связь, ошибки. Одно и то же пишет не чаще раза в минуту.
/// </summary>
public sealed class GeneralTopic(TelegramGroup group, ILogger logger)
{
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromMinutes(1);

    private readonly Channel<string> _posted = Channel.CreateUnbounded<string>();

    /// <summary>
    /// Ставит сообщение в очередь и не ждёт отправки.
    /// </summary>
    public void Post(string html) => _posted.Writer.TryWrite(html);

    /// <summary>
    /// Отправляет сообщения из очереди, пока не отменён токен.
    /// </summary>
    public async Task SendPostedAsync(CancellationToken cancellationToken)
    {
        var lastSentAt = new Dictionary<string, DateTime>();
        try
        {
            await foreach (var html in _posted.Reader.ReadAllAsync(cancellationToken))
            {
                if (DateTime.UtcNow - lastSentAt.GetValueOrDefault(html) >= RepeatInterval)
                {
                    lastSentAt[html] = DateTime.UtcNow;
                    await SendAsync(html, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SendAsync(string html, CancellationToken cancellationToken)
    {
        try
        {
            await group.SendTextAsync(html, new SendOptions(), cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Не удалось написать в General: {Text}", html);
        }
    }
}
