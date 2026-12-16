namespace fove_backend.Services.Email;

/// <summary>The look shared by every email. Callers encode what users typed.</summary>
public static class EmailLayout
{
    public static string Page(string title, string contentHtml) => $"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>{title}</title>
        </head>
        <body style="margin:0;padding:0;background:#f7f9f6;font-family:'Plus Jakarta Sans','Segoe UI',Arial,sans-serif;color:#14231b;">
          <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f7f9f6;padding:32px 16px;">
            <tr><td align="center">
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:520px;background:#ffffff;border:1px solid #dce4da;border-radius:14px;overflow:hidden;">
                <tr><td style="background:#103a29;padding:22px 32px;font-size:18px;font-weight:700;color:#ffffff;">
                  FOVE <span style="font-weight:400;color:#b7f56a;">Road Sense</span>
                </td></tr>
                <tr><td style="padding:32px;">
                  <h1 style="margin:0 0 14px;font-size:24px;line-height:1.25;font-weight:600;">{title}</h1>
                  {contentHtml}
                </td></tr>
              </table>
              <p style="margin:20px 0 0;font-size:12px;color:#66756b;">Smarter roads. Safer journeys.</p>
            </td></tr>
          </table>
        </body>
        </html>
        """;

    public static string Text(string html) =>
        $"""<p style="margin:0 0 24px;font-size:15px;line-height:1.65;color:#4f5f55;">{html}</p>""";

    public static string Note(string html) =>
        $"""<p style="margin:0 0 10px;font-size:14px;line-height:1.65;color:#4f5f55;">{html}</p>""";

    public static string Code(string code) =>
        $"""<p style="margin:0 0 24px;padding:20px 8px;background:#edf2eb;border-radius:10px;text-align:center;font-size:32px;font-weight:700;letter-spacing:6px;color:#174c35;">{code}</p>""";
}
