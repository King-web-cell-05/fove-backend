using System.Security.Claims;
using fove_backend.DTOs.Hazards;
using fove_backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace fove_backend.Controllers;

[ApiController]
[Route("api/hazards")]
[Authorize]
public class HazardsController(
    HazardMapService map,
    HazardCrowdService crowd) : ControllerBase
{
    public const string ConfirmRateLimitPolicy = "confirm-hazard";
    public const string ReadRateLimitPolicy = "read-hazards";

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    /// <summary>Hazards inside a map area, newest first.</summary>
    [HttpGet]
    [EnableRateLimiting(ReadRateLimitPolicy)]
    [ProducesResponseType<MapResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Find(
        [FromQuery] MapQuery query,
        CancellationToken cancellationToken) =>
        Ok(await map.FindAsync(query, UserId, cancellationToken));

    /// <summary>Open hazards of one category within 100 m, nearest first.</summary>
    [HttpGet("same")]
    [EnableRateLimiting(ReadRateLimitPolicy)]
    [ProducesResponseType<IReadOnlyList<NearbyHazard>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Same(
        [FromQuery] SameHazardQuery query,
        CancellationToken cancellationToken) =>
        Ok(await crowd.FindSameAsync(
            query.Latitude!.Value,
            query.Longitude!.Value,
            query.CategoryId!.Value,
            UserId,
            cancellationToken));

    /// <summary>Saves whether the person says it is still there. They can change it later.</summary>
    [HttpPost("{id:guid}/confirmation")]
    [EnableRateLimiting(ConfirmRateLimitPolicy)]
    [ProducesResponseType<ConfirmationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Confirm(
        Guid id,
        ConfirmationRequest request,
        CancellationToken cancellationToken) =>
        await crowd.ConfirmAsync(id, request.StillThere!.Value, UserId, cancellationToken) switch
        {
            ConfirmStatus.Saved => Ok(await crowd.CountAsync(id, cancellationToken)),
            ConfirmStatus.Closed => Problem(
                detail: "This hazard is already resolved.",
                statusCode: StatusCodes.Status409Conflict),
            _ => Problem(
                detail: "This hazard is no longer on the map.",
                statusCode: StatusCodes.Status404NotFound)
        };
}
