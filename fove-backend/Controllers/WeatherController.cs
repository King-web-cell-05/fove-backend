using fove_backend.DTOs.Places;
using fove_backend.DTOs.Weather;
using fove_backend.Services.Weather;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace fove_backend.Controllers;

[ApiController]
[Route("api/weather")]
[Authorize]
public class WeatherController(IWeatherService weather) : ControllerBase
{
    public const string RateLimitPolicy = "weather";

    [HttpGet]
    [EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType<WeatherResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Get(
        [FromQuery] LocationQuery query,
        CancellationToken cancellationToken)
    {
        var result = await weather.GetAsync(
            query.Latitude!.Value,
            query.Longitude!.Value,
            cancellationToken);

        return result is null
            ? Problem(
                detail: "The weather is not available right now. Please try again shortly.",
                statusCode: StatusCodes.Status503ServiceUnavailable)
            : Ok(result);
    }
}
