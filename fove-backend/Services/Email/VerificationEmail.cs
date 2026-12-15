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

        var html = $"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Verify your email</title>
            </head>
            <body style="margin:0;padding:0;background:#f7f9f6;font-family:'Plus Jakarta Sans','Segoe UI',Arial,sans-serif;color:#14231b;">
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f7f9f6;padding:32px 16px;">
                <tr><td align="center">
                  <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:520px;background:#ffffff;border:1px solid #dce4da;border-radius:14px;overflow:hidden;">
                    <tr><td style="background:#103a29;padding:22px 32px;font-size:18px;font-weight:700;color:#ffffff;">
                      FOVE <span style="font-weight:400;color:#b7f56a;">Road Sense</span>
                    </td></tr>
                    <tr><td style="padding:32px;">
                      <h1 style="margin:0 0 14px;font-size:24px;line-height:1.25;font-weight:600;">Verify your email</h1>
                      <p style="margin:0 0 24px;font-size:15px;line-height:1.65;color:#4f5f55;">Hello {name}, enter this code to finish creating your account.</p>
                      <p style="margin:0 0 24px;padding:20px 8px;background:#edf2eb;border-radius:10px;text-align:center;font-size:34px;font-weight:700;letter-spacing:8px;color:#174c35;">{code}</p>
                      <p style="margin:0 0 10px;font-size:14px;line-height:1.65;color:#4f5f55;">The code expires in {expiresInMinutes} minutes and works once.</p>
                      <p style="margin:0;font-size:14px;line-height:1.65;color:#4f5f55;">If you did not create this account, ignore this email and do not share the code.</p>
                    </td></tr>
                  </table>
                  <p style="margin:20px 0 0;font-size:12px;color:#66756b;">Smarter roads. Safer journeys.</p>
                </td></tr>
              </table>
            </body>
            </html>
            """;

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
