using System.Security.Claims;
using fove_backend.DTOs.Admin;
using fove_backend.DTOs.Reports;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace fove_backend.Controllers;

/// <summary>
/// The role is checked here for every request, whatever the website shows.
/// </summary>
[ApiController]
[Route("api/admin/hazards")]
[Authorize(Roles = AppRoles.Admin)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public class AdminController(HazardReviewService reviews) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<PagedResponse<ReviewSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] ReviewListQuery query,
        CancellationToken cancellationToken) =>
        Ok(await reviews.ListAsync(query, cancellationToken));

    [HttpGet("counts")]
    [ProducesResponseType<ReviewCounts>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Counts(CancellationToken cancellationToken) =>
        Ok(await reviews.CountAsync(cancellationToken));

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ReviewDetails>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var hazard = await reviews.FindAsync(id, cancellationToken);
        return hazard is null ? NotFound() : Ok(hazard);
    }

    /// <summary>Corrects a hazard, changes its status, or both at once.</summary>
    [HttpPost("{id:guid}/review")]
    [ProducesResponseType<ReviewDetails>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Review(
        Guid id,
        ReviewRequest request,
        CancellationToken cancellationToken)
    {
        var status = await reviews.ReviewAsync(
            id,
            request,
            User.FindFirstValue(ClaimTypes.NameIdentifier)!,
            cancellationToken);

        switch (status)
        {
            case ReviewStatus.Saved:
                return Ok(await reviews.FindAsync(id, cancellationToken));
            case ReviewStatus.NotFound:
                return NotFound();
            case ReviewStatus.UnknownCategory:
                ModelState.AddModelError(
                    nameof(request.CategoryId),
                    "Choose a category from the list.");
                return ValidationProblem();
            case ReviewStatus.NotAllowed:
                return Problem(
                    detail: "A hazard cannot go from its current status to this one.",
                    statusCode: StatusCodes.Status409Conflict);
            default:
                return Problem(
                    detail: "Someone else just changed this hazard. Load it again to see the latest status.",
                    statusCode: StatusCodes.Status409Conflict);
        }
    }

    [HttpGet("{id:guid}/photos/{photoId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Photo(
        Guid id,
        Guid photoId,
        CancellationToken cancellationToken)
    {
        var photo = await reviews.OpenPhotoAsync(id, photoId, cancellationToken);
        if (photo is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(photo, "image/jpeg");
    }
}
