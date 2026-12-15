using System.Security.Claims;
using fove_backend.DTOs.Admin;
using fove_backend.DTOs.Reports;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace fove_backend.Controllers;

/// <summary>
/// Holds personal details, so nothing here may be cached or shown to non-admins.
/// </summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Roles = AppRoles.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public class AdminUsersController(
    UserListService users,
    UserSuspensionService suspensions) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<PagedResponse<UserSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] UserListQuery query,
        CancellationToken cancellationToken) =>
        Ok(await users.ListAsync(query, cancellationToken));

    [HttpGet("counts")]
    [ProducesResponseType<UserCounts>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Counts(CancellationToken cancellationToken) =>
        Ok(await users.CountAsync(cancellationToken));

    /// <summary>Suspends or restores an account. Its reports stay as they are.</summary>
    [HttpPost("{id}/suspension")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetSuspension(string id, SuspensionRequest request)
    {
        var status = await suspensions.SetAsync(
            id,
            request.Suspended!.Value,
            User.FindFirstValue(ClaimTypes.NameIdentifier)!);

        return status switch
        {
            SuspensionStatus.Saved => NoContent(),
            SuspensionStatus.NotFound => Problem(
                detail: "This account no longer exists.",
                statusCode: StatusCodes.Status404NotFound),
            SuspensionStatus.IsAdmin => Problem(
                detail: "Admins cannot be suspended. Remove the admin role on the server first.",
                statusCode: StatusCodes.Status409Conflict),
            _ => Problem(
                detail: "This account was just changed. Please try again.",
                statusCode: StatusCodes.Status409Conflict)
        };
    }
}
