using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using fove_backend.Models;

namespace fove_backend.Services.Push;

public enum PushResult
{
    Sent,
    /// <summary>The device no longer wants alerts, so forget it.</summary>
    Gone,
    Failed
}

/// <param name="Url">The page that opens when someone presses the alert.</param>
/// <param name="Tag">A newer alert with the same tag replaces the older one.</param>
public record PushMessage(string Title, string Body, string Url, string Tag);

public class PushSender(HttpClient http, PushKeys keys, ILogger<PushSender> logger)
{
    /// <summary>A hazard on the road is no news any more after this.</summary>
    private static readonly TimeSpan UsefulFor = TimeSpan.FromHours(12);

    /// <summary>
    /// The address comes from the browser, so without this list anyone could make our
    /// server call any address they like.
    /// </summary>
    public static bool IsPushService(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && uri is { Scheme: "https", IsDefaultPort: true, UserInfo: "" }
        && (uri.Host == "fcm.googleapis.com"
            || uri.Host.EndsWith(".push.services.mozilla.com", StringComparison.Ordinal)
            || uri.Host.EndsWith(".push.apple.com", StringComparison.Ordinal)
            || uri.Host.EndsWith(".notify.windows.com", StringComparison.Ordinal));

    public async Task<PushResult> SendAsync(
        PushDevice device,
        PushMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = new Uri(device.Endpoint);
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new ByteArrayContent(PushCrypto.Encrypt(
                    JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web),
                    device.P256dh,
                    device.Auth))
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.ContentEncoding.Add("aes128gcm");
            request.Headers.TryAddWithoutValidation("Authorization", keys.Authorization(endpoint));
            request.Headers.Add("TTL", ((int)UsefulFor.TotalSeconds).ToString());
            request.Headers.Add("Urgency", "high");

            using var response = await http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return PushResult.Sent;
            }

            // Never log the endpoint: whoever has it can reach the device.
            logger.LogWarning(
                "{Host} answered {Status} to an alert.",
                endpoint.Host,
                (int)response.StatusCode);
            return response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone
                ? PushResult.Gone
                : PushResult.Failed;
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning("An alert was not sent: {Reason}.", exception.GetType().Name);
            return PushResult.Failed;
        }
    }
}
