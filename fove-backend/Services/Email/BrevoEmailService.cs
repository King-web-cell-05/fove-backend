using fove_backend.Configuration;
using Microsoft.Extensions.Options;

namespace fove_backend.Services.Email;

public class BrevoEmailService(
    HttpClient httpClient,
    IOptions<BrevoOptions> options,
    ILogger<BrevoEmailService> logger) : IEmailService
{
    public async Task<bool> SendAsync(
        EmailMessage message,
        CancellationToken cancellationToken)
    {
        var brevo = options.Value;

        if (!brevo.IsConfigured)
        {
            logger.LogError("Email was not sent: the Brevo configuration is incomplete.");
            return false;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "v3/smtp/email");
        request.Headers.Add("api-key", brevo.ApiKey);
        request.Content = JsonContent.Create(new
        {
            sender = new { name = brevo.SenderName, email = brevo.SenderEmail },
            to = new[] { new { email = message.ToAddress } },
            subject = message.Subject,
            htmlContent = message.HtmlBody,
            textContent = message.TextBody
        });

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            // Log the status only. The body can repeat the recipient's details.
            logger.LogError(
                "Brevo rejected an email with status {StatusCode}.",
                (int)response.StatusCode);
            return false;
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "Brevo could not be reached.");
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("The request to Brevo timed out.");
            return false;
        }
    }
}
