using fove_backend.DTOs.Places;
using fove_backend.Services.Places;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace fove_backend.Controllers;

[ApiController]
[Route("api/places")]
[Authorize]
[EnableRateLimiting(RateLimitPolicy)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
public class PlacesController(
    PlaceSearchService places,
    PlacePhotoService photos,
    NamedPhotoService namedPhotos) : ControllerBase
{
    public const string RateLimitPolicy = "places";

    [HttpGet("search")]
    [ProducesResponseType<IReadOnlyList<PlaceResult>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(
        [FromQuery] PlaceSearchQuery query,
        CancellationToken cancellationToken) =>
        OkOrUnavailable(
            await places.SearchAsync(query.Q, cancellationToken),
            "Place search is not available right now. Please try again shortly.");

    [HttpGet("name")]
    [ProducesResponseType<PlaceName>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Name(
        [FromQuery] LocationQuery query,
        CancellationToken cancellationToken) =>
        OkOrUnavailable(
            await places.NameAsync(
                query.Latitude!.Value,
                query.Longitude!.Value,
                cancellationToken),
            "The name of this place is not available right now.");

    [HttpGet("photos")]
    [ProducesResponseType<IReadOnlyList<PlacePhoto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Photos(
        [FromQuery] LocationQuery query,
        CancellationToken cancellationToken) =>
        OkOrUnavailable(
            await photos.NearAsync(
                query.Latitude!.Value,
                query.Longitude!.Value,
                cancellationToken),
            "Photos are not available right now.");

    /// <summary>Photos of one road or place itself, rather than of what is around it.</summary>
    [HttpGet("photos/named")]
    [ProducesResponseType<IReadOnlyList<NamedPhoto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> NamedPhotos(
        [FromQuery] NamedPhotoQuery query,
        CancellationToken cancellationToken) =>
        OkOrUnavailable(
            await namedPhotos.FindAsync(
                query.Name,
                query.Latitude!.Value,
                query.Longitude!.Value,
                cancellationToken),
            "Photos are not available right now.");

    private IActionResult OkOrUnavailable(object? result, string problem) =>
        result is null
            ? Problem(detail: problem, statusCode: StatusCodes.Status503ServiceUnavailable)
            : Ok(result);
}
