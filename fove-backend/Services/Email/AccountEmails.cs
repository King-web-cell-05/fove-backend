using System.Text.Encodings.Web;

namespace fove_backend.Services.Email;

public static class AccountEmails
{
    public static EmailMessage Deleted(string toAddress, string fullName)
    {
        var name = HtmlEncoder.Default.Encode(fullName);

        return new EmailMessage(
            toAddress,
            "Your FOVE Road Sense account was deleted",
            EmailLayout.Page(
                "Your account was deleted",
                EmailLayout.Text($"Hello {name}, your account was deleted as you asked. Hazards you reported stay on the map without your name.")
                + EmailLayout.Note("This can't be undone, but you are welcome to register again at any time.")
                + EmailLayout.Note("If this was not you, someone knew your password. Change it wherever else you use it.")),
            $"""
            Hello {fullName},

            Your FOVE Road Sense account was deleted as you asked. Hazards you
            reported stay on the map without your name.

            This can't be undone, but you are welcome to register again at any time.

            If this was not you, someone knew your password. Change it wherever
            else you use it.
            """);
    }
}
