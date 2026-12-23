using System.Security.Claims;
using fove_backend.DTOs.Push;
using fove_backend.Services.Push;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace fove_backend.Controllers;

/// <summary>Switches alerts on and off for the device someone is using.</summary>
[ApiController]
[Route("api/push")]
[Authorize]
[EnableRateLimiting(RateLimitPolicy)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
public class PushController(PushDeviceService devices, PushKeys keys) : ControllerBase
{
    public const string RateLimitPolicy = "push";

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet("key")]
    [ProducesResponseType<PushKeyResponse>(StatusCodes.Status200OK)]
    public IActionResult Key() => Ok(new PushKeyResponse(keys.PublicKey));

    [HttpPost("devices")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Save(
        PushDeviceRequest request,
        CancellationToken cancellationToken)
    {
        if (!PushSender.IsPushService(request.Endpoint)
            || !PushCrypto.AreKeys(request.P256dh, request.Auth))
        {
            return Problem(
                detail: "Alerts are not supported in this browser yet.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        await devices.SaveAsync(request, UserId, cancellationToken);
        return NoContent();
    }

    /// <summary>A POST, because the address of a device must not end up in server logs.</summary>
    [HttpPost("devices/remove")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Remove(
        PushEndpointRequest request,
        CancellationToken cancellationToken)
    {
        await devices.RemoveAsync(request.Endpoint, UserId, cancellationToken);
        return NoContent();
    }

    [HttpPost("test")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Test(
        PushEndpointRequest request,
        CancellationToken cancellationToken) =>
        await devices.TestAsync(request.Endpoint, UserId, cancellationToken) switch
        {
            PushResult.Sent => NoContent(),
            null or PushResult.Gone => Problem(
                detail: "Alerts are off on this device. Switch them on again.",
                statusCode: StatusCodes.Status404NotFound),
            _ => Problem(
                detail: "The test alert could not be sent. Please try again shortly.",
                statusCode: StatusCodes.Status503ServiceUnavailable)
        };
}
