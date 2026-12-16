using System.Text.Encodings.Web;

namespace fove_backend.Services.Email;

public static class PasswordEmails
{
    public static EmailMessage Reset(
        string toAddress,
        string fullName,
        string code,
        int expiresInMinutes)
    {
        var name = HtmlEncoder.Default.Encode(fullName);

        return new EmailMessage(
            toAddress,
            "Reset your FOVE Road Sense password",
            EmailLayout.Page(
                "Reset your password",
                EmailLayout.Text($"Hello {name}, enter this code to choose a new password.")
                + EmailLayout.Code(code)
                + EmailLayout.Note($"The code expires in {expiresInMinutes} minutes and works once.")
                + EmailLayout.Note("If you did not ask for this, ignore this email. Your password stays the same. Never share the code, not even with us.")),
            $"""
            Hello {fullName},

            Your FOVE Road Sense password reset code is {code}

            It expires in {expiresInMinutes} minutes and works once.
            If you did not ask for this, ignore this email. Your password stays the same.
            Never share the code, not even with us.
            """);
    }

    public static EmailMessage Changed(string toAddress, string fullName)
    {
        var name = HtmlEncoder.Default.Encode(fullName);

        return new EmailMessage(
            toAddress,
            "Your FOVE Road Sense password was changed",
            EmailLayout.Page(
                "Your password was changed",
                EmailLayout.Text($"Hello {name}, the password of your account was just changed. You were signed out everywhere and can sign in with the new password.")
                + EmailLayout.Note("If this was not you, someone may have access to your email. Secure your email account first, then choose \"Forgot password?\" on our sign-in page.")),
            $"""
            Hello {fullName},

            The password of your FOVE Road Sense account was just changed.
            You were signed out everywhere and can sign in with the new password.

            If this was not you, someone may have access to your email. Secure your
            email account first, then choose "Forgot password?" on our sign-in page.
            """);
    }
}
