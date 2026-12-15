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
public class AdminUsersController(UserListService users) : ControllerBase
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
}
