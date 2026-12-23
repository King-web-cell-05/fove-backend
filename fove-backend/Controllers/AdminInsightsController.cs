using fove_backend.DTOs.Admin;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace fove_backend.Controllers;

[ApiController]
[Route("api/admin/insights")]
[Authorize(Roles = AppRoles.Admin)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public class AdminInsightsController(InsightsService insights) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<InsightsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Get(
        [FromQuery] InsightsQuery query,
        CancellationToken cancellationToken) =>
        Ok(await insights.GetAsync(query, cancellationToken));

    [HttpGet("without-state")]
    [ProducesResponseType<IReadOnlyList<HazardWithoutState>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> WithoutState(CancellationToken cancellationToken) =>
        Ok(await insights.GetWithoutStateAsync(cancellationToken));

    [HttpPost("state")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetState(
        HazardStateRequest request,
        CancellationToken cancellationToken)
    {
        if (await insights.SetStateAsync(request, cancellationToken))
        {
            return NoContent();
        }

        ModelState.AddModelError(nameof(request.State), "This is not a Nigerian state.");
        return ValidationProblem();
    }
}
