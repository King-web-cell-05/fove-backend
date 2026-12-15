namespace fove_backend.DTOs.Weather;

public enum WeatherCondition
{
    Clear,
    Cloudy,
    Fog,
    Drizzle,
    Rain,
    HeavyRain,
    Thunderstorm,
    Snow
}

public record WeatherResponse(
    DateTimeOffset UpdatedAt,
    WeatherCondition Condition,
    bool IsDay,
    double TemperatureC,
    double FeelsLikeC,
    double RainMm,
    double WindKmh,
    double GustsKmh,
    double? VisibilityKm,
    IReadOnlyList<HourForecast> Hours);

public record HourForecast(
    DateTimeOffset Time,
    WeatherCondition Condition,
    double TemperatureC,
    int? RainChance);
