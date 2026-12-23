using System.Security.Claims;
using fove_backend.DTOs.Saved;
using fove_backend.Services;
using fove_backend.Services.Trips;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace fove_backend.Controllers;

/// <summary>Someone's own places and trips. Nobody else can see them, admins included.</summary>
[ApiController]
[Route("api/saved")]
[Authorize]
[EnableRateLimiting(RateLimitPolicy)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
public class SavedController(SavedService saved) : ControllerBase
{
    public const string RateLimitPolicy = "saved";

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet("places")]
    [ProducesResponseType<IReadOnlyList<SavedPlaceResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Places(CancellationToken cancellationToken) =>
        Ok(await saved.GetPlacesAsync(UserId, cancellationToken));

    /// <summary>Answers with the whole new list.</summary>
    [HttpPost("places")]
    [ProducesResponseType<IReadOnlyList<SavedPlaceResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SavePlace(
        SavePlaceRequest request,
        CancellationToken cancellationToken) =>
        await saved.SavePlaceAsync(request, UserId, cancellationToken) == SaveStatus.Saved
            ? Ok(await saved.GetPlacesAsync(UserId, cancellationToken))
            : Problem(
                detail: $"You can save up to {SavedService.MaxPlaces} places. Remove one first.",
                statusCode: StatusCodes.Status409Conflict);

    [HttpDelete("places/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeletePlace(Guid id, CancellationToken cancellationToken) =>
        await saved.DeletePlaceAsync(id, UserId, cancellationToken) ? NoContent() : NotFound();

    [HttpGet("trips")]
    [ProducesResponseType<IReadOnlyList<SavedTripResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Trips(CancellationToken cancellationToken) =>
        Ok(await saved.GetTripsAsync(UserId, cancellationToken));

    /// <summary>Answers with the whole new list.</summary>
    [HttpPost("trips")]
    [ProducesResponseType<IReadOnlyList<SavedTripResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SaveTrip(
        SaveTripRequest request,
        CancellationToken cancellationToken)
    {
        if (RouteLine.Distance(
                request.From!.Latitude!.Value,
                request.From.Longitude!.Value,
                request.To!.Latitude!.Value,
                request.To.Longitude!.Value) < 0.05)
        {
            ModelState.AddModelError(nameof(request.To), "Choose two different places.");
            return ValidationProblem();
        }

        return await saved.SaveTripAsync(request, UserId, cancellationToken) switch
        {
            SaveStatus.Saved => Ok(await saved.GetTripsAsync(UserId, cancellationToken)),
            SaveStatus.TooMany => Problem(
                detail: $"You can save up to {SavedService.MaxTrips} trips. Remove one first.",
                statusCode: StatusCodes.Status409Conflict),
            SaveStatus.NoRoute => Problem(
                detail: "No route was found between these places.",
                statusCode: StatusCodes.Status404NotFound),
            _ => Problem(
                detail: "Directions are not available right now. Please try again shortly.",
                statusCode: StatusCodes.Status503ServiceUnavailable)
        };
    }

    [HttpPost("trips/{id:guid}/alerts")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetAlerts(
        Guid id,
        TripAlertsRequest request,
        CancellationToken cancellationToken) =>
        await saved.SetAlertsAsync(id, request.Alerts!.Value, UserId, cancellationToken)
            ? NoContent()
            : NotFound();

    [HttpDelete("trips/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteTrip(Guid id, CancellationToken cancellationToken) =>
        await saved.DeleteTripAsync(id, UserId, cancellationToken) ? NoContent() : NotFound();
}
