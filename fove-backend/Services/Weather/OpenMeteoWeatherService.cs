using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using fove_backend.DTOs.Weather;
using Microsoft.Extensions.Caching.Memory;

namespace fove_backend.Services.Weather;

/// <summary>
/// Weather from Open-Meteo. The service only ever sees this server and a
/// location rounded to about 11 km, never who asked or exactly where they are.
/// </summary>
public class OpenMeteoWeatherService(
    HttpClient http,
    IMemoryCache cache,
    ILogger<OpenMeteoWeatherService> logger) : IWeatherService
{
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(15);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public async Task<WeatherResponse?> GetAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken)
    {
        // Rounding also means nearby people share one cached answer.
        var lat = latitude.ToString("F1", CultureInfo.InvariantCulture);
        var lng = longitude.ToString("F1", CultureInfo.InvariantCulture);
        var key = $"weather:{lat},{lng}";

        if (cache.TryGetValue(key, out WeatherResponse? cached))
        {
            return cached;
        }

        try
        {
            var forecast = await http.GetFromJsonAsync<Forecast>(
                $"v1/forecast?latitude={lat}&longitude={lng}"
                + "&current=temperature_2m,apparent_temperature,precipitation,weather_code,"
                + "wind_speed_10m,wind_gusts_10m,visibility,is_day"
                + "&hourly=temperature_2m,precipitation_probability,weather_code"
                + "&forecast_hours=13&timeformat=unixtime",
                Json,
                cancellationToken);

            if (forecast is not { Current: not null, Hourly: not null })
            {
                throw new JsonException("The weather answer was incomplete.");
            }

            var weather = ToResponse(forecast);
            cache.Set(key, weather, CacheTime);
            return weather;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or JsonException
            || (exception is OperationCanceledException
                && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning(
                "Weather could not be fetched: {Reason}.",
                exception.GetType().Name);
            return null;
        }
    }

    private static WeatherResponse ToResponse(Forecast forecast)
    {
        var now = forecast.Current;
        var hourly = forecast.Hourly;

        return new WeatherResponse(
            DateTimeOffset.FromUnixTimeSeconds(now.Time),
            ToCondition(now.WeatherCode),
            now.IsDay == 1,
            now.Temperature,
            now.ApparentTemperature,
            now.Precipitation,
            now.WindSpeed,
            now.WindGusts,
            now.Visibility / 1000,
            [.. hourly.Time
                .Select((time, index) => new HourForecast(
                    DateTimeOffset.FromUnixTimeSeconds(time),
                    ToCondition(hourly.WeatherCode[index]),
                    hourly.Temperature[index],
                    hourly.PrecipitationProbability[index]))
                .Where(hour => hour.Time.ToUnixTimeSeconds() > now.Time)]);
    }

    // WMO weather codes: https://open-meteo.com/en/docs
    private static WeatherCondition ToCondition(int code) => code switch
    {
        0 or 1 => WeatherCondition.Clear,
        2 or 3 => WeatherCondition.Cloudy,
        45 or 48 => WeatherCondition.Fog,
        >= 51 and <= 57 => WeatherCondition.Drizzle,
        65 or 67 or 82 => WeatherCondition.HeavyRain,
        >= 61 and <= 66 or 80 or 81 => WeatherCondition.Rain,
        >= 71 and <= 77 or 85 or 86 => WeatherCondition.Snow,
        >= 95 => WeatherCondition.Thunderstorm,
        _ => WeatherCondition.Cloudy
    };

    private sealed record Forecast(Current Current, Hourly Hourly);

    private sealed record Current(
        long Time,
        [property: JsonPropertyName("temperature_2m")] double Temperature,
        double ApparentTemperature,
        double Precipitation,
        int WeatherCode,
        [property: JsonPropertyName("wind_speed_10m")] double WindSpeed,
        [property: JsonPropertyName("wind_gusts_10m")] double WindGusts,
        double? Visibility,
        int IsDay);

    private sealed record Hourly(
        long[] Time,
        [property: JsonPropertyName("temperature_2m")] double[] Temperature,
        int?[] PrecipitationProbability,
        int[] WeatherCode);
}
