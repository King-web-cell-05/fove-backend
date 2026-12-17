using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace fove_backend.Services;

/// <summary>
/// Online, the website passes requests on and proves itself with a secret key. It also
/// says which address the visitor has, which the sign-in limit counts by. Requests
/// without the key are refused, so nobody can go around the website and invent one.
/// </summary>
public static class WebsiteOnly
{
    public const string KeySetting = "Website:ProxyKey";
    public const string KeyHeader = "X-Fove-Proxy-Key";
    public const string VisitorHeader = "X-Fove-Visitor-Ip";
    public const string HealthPath = "/health";

    public static void UseWebsiteOnly(this WebApplication app)
    {
        var key = app.Configuration[KeySetting];
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(key.Trim()));

        app.Use(async (context, next) =>
        {
            if (context.Request.Path == HealthPath)
            {
                await next(context);
                return;
            }

            var given = SHA256.HashData(
                Encoding.UTF8.GetBytes(context.Request.Headers[KeyHeader].ToString()));
            if (!CryptographicOperations.FixedTimeEquals(given, expected))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(
                    new ProblemDetails
                    {
                        Status = StatusCodes.Status403Forbidden,
                        Title = "Forbidden",
                        Detail = "Please use the website."
                    },
                    options: null,
                    contentType: "application/problem+json");
                return;
            }

            if (IPAddress.TryParse(context.Request.Headers[VisitorHeader], out var visitor))
            {
                context.Connection.RemoteIpAddress = visitor;
            }

            await next(context);
        });
    }
}
