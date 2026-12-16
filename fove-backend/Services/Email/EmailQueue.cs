using System.Threading.Channels;

namespace fove_backend.Services.Email;

public interface IEmailQueue
{
    /// <summary>Returns at once. The email is sent in the background.</summary>
    void Add(EmailMessage message);
}

/// <summary>
/// Sends emails that nobody is waiting for, one after the other. They are kept
/// in memory only, so a restart loses the ones that were not sent yet.
/// </summary>
public class EmailQueue(IServiceScopeFactory scopes, ILogger<EmailQueue> logger)
    : BackgroundService, IEmailQueue
{
    private readonly Channel<EmailMessage> _waiting = Channel.CreateUnbounded<EmailMessage>();

    public void Add(EmailMessage message) => _waiting.Writer.TryWrite(message);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in _waiting.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var email = scope.ServiceProvider.GetRequiredService<IEmailService>();
                if (!await email.SendAsync(message, stoppingToken))
                {
                    logger.LogWarning("An email in the background queue was not sent.");
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // One bad email must not stop the ones after it.
                logger.LogError(exception, "An email in the background queue failed.");
            }
        }
    }
}
