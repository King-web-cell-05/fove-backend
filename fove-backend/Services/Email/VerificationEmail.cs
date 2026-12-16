using System.Text.Encodings.Web;

namespace fove_backend.Services.Email;

public static class VerificationEmail
{
    public static EmailMessage Create(
        string toAddress,
        string fullName,
        string code,
        int expiresInMinutes)
    {
        // The name is typed by the user, so it must be encoded before it goes into HTML.
        var name = HtmlEncoder.Default.Encode(fullName);

        var html = EmailLayout.Page(
            "Verify your email",
            EmailLayout.Text($"Hello {name}, enter this code to finish creating your account.")
            + EmailLayout.Code(code)
            + EmailLayout.Note($"The code expires in {expiresInMinutes} minutes and works once.")
            + EmailLayout.Note("If you did not create this account, ignore this email and do not share the code."));

        var text = $"""
            Hello {fullName},

            Your FOVE Road Sense verification code is {code}

            It expires in {expiresInMinutes} minutes and works once.
            If you did not create this account, ignore this email and do not share the code.
            """;

        return new EmailMessage(
            toAddress,
            "Your FOVE Road Sense verification code",
            html,
            text);
    }
}
