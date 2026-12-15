namespace fove_backend.Services.Email;

public record EmailMessage(
    string ToAddress,
    string Subject,
    string HtmlBody,
    string TextBody);

public interface IEmailService
{
    /// <summary>Returns false when the email could not be handed to the provider.</summary>
    Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
