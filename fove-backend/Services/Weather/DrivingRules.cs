using fove_backend.DTOs.Weather;

namespace fove_backend.Services.Weather;

/// <summary>
/// Plain rules that turn weather into driving advice. They know nothing about
/// the road itself, so "no warning" never means that a road is safe.
/// </summary>
public static class DrivingRules
{
    public static DrivingAdvice For(
        WeatherCondition condition,
        double? visibilityKm,
        double gustsKmh,
        IEnumerable<HourForecast> nextHours)
    {
        var danger = new List<string>();
        var care = new List<string>();

        switch (condition)
        {
            case WeatherCondition.Thunderstorm:
                danger.Add("Thunderstorm now. Wait until it passes if you can.");
                break;
            case WeatherCondition.HeavyRain:
                danger.Add("Heavy rain now. Never drive through moving water.");
                break;
            case WeatherCondition.Rain or WeatherCondition.Drizzle:
                care.Add("Wet roads. Slow down and leave more space in front of you.");
                break;
        }

        if (visibilityKm < 1)
        {
            danger.Add("You can see less than 1 km ahead. Use dipped headlights.");
        }
        else if (condition == WeatherCondition.Fog || visibilityKm < 4)
        {
            care.Add("It is harder to see far ahead. Use dipped headlights.");
        }

        if (gustsKmh >= 60)
        {
            danger.Add("Very strong gusts. Motorcycles and high vehicles should wait.");
        }
        else if (gustsKmh >= 40)
        {
            care.Add("Strong gusts. Take extra care on bridges and motorcycles.");
        }

        var stormNow = condition is WeatherCondition.Thunderstorm or WeatherCondition.HeavyRain;
        if (!stormNow && nextHours.Take(3).Any(hour =>
            hour.Condition is WeatherCondition.Thunderstorm or WeatherCondition.HeavyRain))
        {
            care.Add("A storm or heavy rain is expected within 3 hours.");
        }

        var level = danger.Count > 0 ? DrivingLevel.Danger
            : care.Count > 0 ? DrivingLevel.Care
            : DrivingLevel.NoWarning;
        return new DrivingAdvice(level, [.. danger, .. care]);
    }
}
