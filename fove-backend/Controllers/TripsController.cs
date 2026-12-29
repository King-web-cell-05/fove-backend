using System.Security.Claims;
using fove_backend.DTOs.Trips;
using fove_backend.Services.Trips;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace fove_backend.Controllers;

[ApiController]
[Route("api/trips")]
[Authorize]
public class TripsController(TripService trips) : ControllerBase
{
    public const string RateLimitPolicy = "trips";

    /// <summary>
    /// Plans one trip that starts now. Nothing is saved. This is a POST so that
    /// people's journeys do not end up in web addresses and server logs.
    /// </summary>
    [HttpPost]
    [EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType<TripResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Plan(
        TripRequest request,
        CancellationToken cancellationToken)
    {
        var apart = RouteLine.Distance(
            request.From!.Latitude!.Value,
            request.From.Longitude!.Value,
            request.To!.Latitude!.Value,
            request.To.Longitude!.Value);
        if (apart < 0.05)
        {
            ModelState.AddModelError(nameof(request.To), "Choose two different places.");
            return ValidationProblem();
        }

        var (status, trip) = await trips.PlanAsync(
            request,
            User.FindFirstValue(ClaimTypes.NameIdentifier)!,
            cancellationToken);

        return status switch
        {
            RouteStatus.Found => Ok(trip),
            RouteStatus.NotPossible => Problem(
                detail: "No route was found. It may be too far for this way of travelling, or there is no mapped road.",
                statusCode: StatusCodes.Status404NotFound),
            _ => Problem(
                detail: "Directions are not available right now. Please try again shortly.",
                statusCode: StatusCodes.Status503ServiceUnavailable)
        };
    }

    /// <summary>
    /// For someone who is travelling: new severe hazards and dangerous weather on the rest
    /// of the way, and another route when that is clearly better. Nothing is saved.
    /// </summary>
    [HttpPost("ahead")]
    [EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType<AheadResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Ahead(
        AheadRequest request,
        CancellationToken cancellationToken)
    {
        if (!RouteLine.IsValid(request.Shape!))
        {
            ModelState.AddModelError(nameof(request.Shape), "This is not a route in Nigeria.");
            return ValidationProblem();
        }

        return Ok(await trips.LookAheadAsync(
            request,
            User.FindFirstValue(ClaimTypes.NameIdentifier)!,
            cancellationToken));
    }
}
