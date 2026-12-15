using System.Security.Claims;
using fove_backend.DTOs.Hazards;
using fove_backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace fove_backend.Controllers;

[ApiController]
[Route("api/hazards")]
[Authorize]
public class HazardsController(HazardMapService map) : ControllerBase
{
    /// <summary>Hazards inside a map area, newest first.</summary>
    [HttpGet]
    [ProducesResponseType<MapResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Find(
        [FromQuery] MapQuery query,
        CancellationToken cancellationToken) =>
        Ok(await map.FindAsync(
            query,
            User.FindFirstValue(ClaimTypes.NameIdentifier)!,
            cancellationToken));
}
