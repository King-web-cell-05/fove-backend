using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using fove_backend.DTOs.Weather;
using fove_backend.Services.Places;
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
                + "wind_speed_10m,wind_gusts_10m,visibility,is_day,relative_humidity_2m,"
                + "cloud_cover,wind_direction_10m,uv_index"
                + "&hourly=temperature_2m,apparent_temperature,precipitation_probability,precipitation,"
                + "weather_code,wind_speed_10m,wind_gusts_10m,visibility,relative_humidity_2m"
                + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_sum,"
                + "precipitation_probability_max,wind_gusts_10m_max,sunrise,sunset"
                + "&forecast_hours=25&forecast_days=5&timezone=Africa%2FLagos&timeformat=unixtime",
                Json,
                cancellationToken);

            if (forecast is not { Current: not null, Hourly: not null, Daily: not null })
            {
                throw new JsonException("The weather answer was incomplete.");
            }

            var weather = ToResponse(forecast);
            cache.Keep(key, weather, CacheTime);
            return weather;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or JsonException
            || (exception is OperationCanceledException
                && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning(
                "Weather could not be fetched: {Reason}.",
                PlaceJson.Reason(exception));
            return null;
        }
    }

    private static WeatherResponse ToResponse(Forecast forecast)
    {
        var now = forecast.Current;
        var hourly = forecast.Hourly;
        var daily = forecast.Daily;
        var condition = ToCondition(now.WeatherCode);
        var visibilityKm = now.Visibility / 1000;

        HourForecast[] hours = [.. hourly.Time
            .Select((time, index) => new HourForecast(
                DateTimeOffset.FromUnixTimeSeconds(time),
                ToCondition(hourly.WeatherCode[index]),
                hourly.Temperature[index],
                hourly.ApparentTemperature[index],
                hourly.PrecipitationProbability[index],
                hourly.Precipitation[index],
                hourly.WindSpeed[index],
                hourly.WindGusts[index],
                hourly.Visibility[index] / 1000,
                hourly.Humidity[index]))
            .Where(hour => hour.Time.ToUnixTimeSeconds() > now.Time)];

        return new WeatherResponse(
            DateTimeOffset.FromUnixTimeSeconds(now.Time),
            condition,
            now.IsDay == 1,
            now.Temperature,
            now.ApparentTemperature,
            now.Precipitation,
            now.WindSpeed,
            now.WindGusts,
            visibilityKm,
            now.Humidity,
            now.CloudCover,
            now.WindDirection,
            now.UvIndex,
            DrivingRules.For(condition, visibilityKm, now.WindGusts, hours),
            hours,
            [.. daily.Time.Select((time, index) => new DayForecast(
                DateTimeOffset.FromUnixTimeSeconds(time),
                ToCondition(daily.WeatherCode[index]),
                daily.High[index],
                daily.Low[index],
                daily.PrecipitationSum[index],
                daily.PrecipitationProbabilityMax[index],
                daily.Gusts[index],
                DateTimeOffset.FromUnixTimeSeconds(daily.Sunrise[index]),
                DateTimeOffset.FromUnixTimeSeconds(daily.Sunset[index])))]);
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

    private sealed record Forecast(Current Current, Hourly Hourly, Daily Daily);

    private sealed record Current(
        long Time,
        [property: JsonPropertyName("temperature_2m")] double Temperature,
        double ApparentTemperature,
        double Precipitation,
        int WeatherCode,
        [property: JsonPropertyName("wind_speed_10m")] double WindSpeed,
        [property: JsonPropertyName("wind_gusts_10m")] double WindGusts,
        double? Visibility,
        int IsDay,
        [property: JsonPropertyName("relative_humidity_2m")] int Humidity,
        int CloudCover,
        [property: JsonPropertyName("wind_direction_10m")] int WindDirection,
        double? UvIndex);

    private sealed record Hourly(
        long[] Time,
        [property: JsonPropertyName("temperature_2m")] double[] Temperature,
        double[] ApparentTemperature,
        int?[] PrecipitationProbability,
        double[] Precipitation,
        int[] WeatherCode,
        [property: JsonPropertyName("wind_speed_10m")] double[] WindSpeed,
        [property: JsonPropertyName("wind_gusts_10m")] double[] WindGusts,
        double?[] Visibility,
        [property: JsonPropertyName("relative_humidity_2m")] int[] Humidity);

    private sealed record Daily(
        long[] Time,
        int[] WeatherCode,
        [property: JsonPropertyName("temperature_2m_max")] double[] High,
        [property: JsonPropertyName("temperature_2m_min")] double[] Low,
        double[] PrecipitationSum,
        int?[] PrecipitationProbabilityMax,
        [property: JsonPropertyName("wind_gusts_10m_max")] double[] Gusts,
        long[] Sunrise,
        long[] Sunset);
}
