using System.Security.Claims;
using fove_backend.DTOs.Reports;
using fove_backend.Services;
using fove_backend.Services.Photos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace fove_backend.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize]
public class ReportsController(
    HazardReportService reports,
    ReportPhotoService photos) : ControllerBase
{
    public const string CreateRateLimitPolicy = "create-report";
    public const string PhotoRateLimitPolicy = "add-photo";

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet("categories")]
    [AllowAnonymous]
    [ProducesResponseType<IReadOnlyList<CategoryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Categories(CancellationToken cancellationToken) =>
        Ok(await reports.GetCategoriesAsync(cancellationToken));

    [HttpPost]
    [EnableRateLimiting(CreateRateLimitPolicy)]
    [ProducesResponseType<ReportDetails>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Create(
        CreateReportRequest request,
        CancellationToken cancellationToken)
    {
        var result = await reports.CreateAsync(request, UserId, cancellationToken);
        if (result.Status == CreateReportStatus.HazardNotAvailable)
        {
            return Problem(
                detail: "That hazard was just closed or is too far from your pin. Please check again.",
                statusCode: StatusCodes.Status409Conflict);
        }

        if (result.Status == CreateReportStatus.AlreadyReported)
        {
            return Problem(
                detail: "You already reported this hazard. You can follow it on your dashboard.",
                statusCode: StatusCodes.Status409Conflict);
        }

        if (result.Status == CreateReportStatus.UnknownCategory)
        {
            ModelState.AddModelError(
                nameof(request.CategoryId),
                "Choose a category from the list.");
            return ValidationProblem();
        }

        return CreatedAtAction(
            nameof(Get),
            new { id = result.ReportId },
            await reports.FindOwnAsync(result.ReportId, UserId, cancellationToken));
    }

    [HttpGet]
    [ProducesResponseType<PagedResponse<ReportSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> List(
        [FromQuery] ReportListQuery query,
        CancellationToken cancellationToken) =>
        Ok(await reports.GetOwnAsync(query, UserId, cancellationToken));

    /// <summary>How many of the user's own reports are at each stage.</summary>
    [HttpGet("counts")]
    [ProducesResponseType<ReportCounts>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Counts(CancellationToken cancellationToken) =>
        Ok(await reports.CountOwnAsync(UserId, cancellationToken));

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ReportDetails>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var report = await reports.FindOwnAsync(id, UserId, cancellationToken);
        return report is null ? NotFound() : Ok(report);
    }

    /// <summary>The request body is the image file itself, one photo per request.</summary>
    [HttpPost("{id:guid}/photos")]
    [EnableRateLimiting(PhotoRateLimitPolicy)]
    [ProducesResponseType<PhotoResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> AddPhoto(Guid id, CancellationToken cancellationToken)
    {
        // Browsers must ask permission (CORS) before sending these types from
        // another site, unlike ordinary form uploads.
        if (Request.ContentType is not ("image/jpeg" or "image/png" or "image/webp"))
        {
            return Problem(
                detail: "Use a JPEG, PNG or WebP photo.",
                statusCode: StatusCodes.Status415UnsupportedMediaType);
        }

        var status = await photos.CheckAsync(id, UserId, cancellationToken);
        if (status != AddPhotoStatus.Added)
        {
            return PhotoProblem(status);
        }

        var upload = await ReadUploadAsync(cancellationToken);
        if (upload is null)
        {
            return Problem(
                detail: "This photo is larger than 10 MB.",
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var result = await photos.AddAsync(id, upload, cancellationToken);
        return result.Status == AddPhotoStatus.Added
            ? CreatedAtAction(nameof(GetPhoto), new { id, photoId = result.Photo!.Id }, result.Photo)
            : PhotoProblem(result.Status);
    }

    [HttpGet("{id:guid}/photos/{photoId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPhoto(
        Guid id,
        Guid photoId,
        CancellationToken cancellationToken)
    {
        var photo = await photos.OpenOwnAsync(id, photoId, UserId, cancellationToken);
        if (photo is null)
        {
            return NotFound();
        }

        // Only this user's browser may keep a copy, never a shared cache.
        Response.Headers.CacheControl = "private, max-age=3600";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(photo, "image/jpeg");
    }

    private ObjectResult PhotoProblem(AddPhotoStatus status) => status switch
    {
        AddPhotoStatus.ReportNotFound => Problem(
            detail: "Report not found.",
            statusCode: StatusCodes.Status404NotFound),
        AddPhotoStatus.ReportClosed => Problem(
            detail: "This report is closed, so photos can no longer be added.",
            statusCode: StatusCodes.Status409Conflict),
        AddPhotoStatus.LimitReached => Problem(
            detail: $"A report can have up to {ReportPhotoService.MaxPhotosPerReport} photos.",
            statusCode: StatusCodes.Status409Conflict),
        _ => Problem(
            detail: "We couldn't read this photo. It may be damaged or too large. Try another one.",
            statusCode: StatusCodes.Status400BadRequest)
    };

    /// <summary>Returns null as soon as the upload is over the size limit.</summary>
    private async Task<byte[]?> ReadUploadAsync(CancellationToken cancellationToken)
    {
        const int limit = ReportPhotoService.MaxUploadBytes;
        if (Request.ContentLength > limit)
        {
            return null;
        }

        using var upload = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (upload.Length + read > limit)
            {
                return null;
            }

            upload.Write(buffer, 0, read);
        }

        return upload.ToArray();
    }
}
