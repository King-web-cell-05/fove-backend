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
    int Humidity,
    int CloudCover,
    int WindFromDegrees,
    double? UvIndex,
    DrivingAdvice Driving,
    IReadOnlyList<HourForecast> Hours,
    IReadOnlyList<DayForecast> Days);

public enum DrivingLevel
{
    NoWarning,
    Care,
    Danger
}

public record DrivingAdvice(DrivingLevel Level, IReadOnlyList<string> Reasons);

public record DayForecast(
    DateTimeOffset Date,
    WeatherCondition Condition,
    double HighC,
    double LowC,
    double RainMm,
    int? RainChance,
    double GustsKmh,
    DateTimeOffset Sunrise,
    DateTimeOffset Sunset);

public record HourForecast(
    DateTimeOffset Time,
    WeatherCondition Condition,
    double TemperatureC,
    double FeelsLikeC,
    int? RainChance,
    double RainMm,
    double WindKmh,
    double GustsKmh,
    double? VisibilityKm,
    int Humidity);
