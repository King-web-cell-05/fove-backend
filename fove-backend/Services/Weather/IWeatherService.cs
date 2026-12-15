using fove_backend.DTOs.Weather;

namespace fove_backend.Services.Weather;

public interface IWeatherService
{
    /// <summary>Returns null when the weather cannot be fetched right now.</summary>
    Task<WeatherResponse?> GetAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken);
}
