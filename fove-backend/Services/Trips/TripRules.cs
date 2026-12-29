using System.Globalization;
using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Trips;
using fove_backend.DTOs.Weather;
using fove_backend.Models;

namespace fove_backend.Services.Trips;

/// <summary>
/// Plain rules that turn the facts about a trip into advice, most serious first.
/// </summary>
public static class TripRules
{
    private static readonly TimeSpan Nigeria = TimeSpan.FromHours(1);

    public static TripReport For(
        TripMode mode,
        Route route,
        DateTimeOffset leaveAt,
        IReadOnlyList<TripHazard> hazards,
        IReadOnlyList<TripWeather> weather)
    {
        var findings = new List<TripFinding>();
        void Add(DrivingLevel level, string text) => findings.Add(new TripFinding(level, text));

        var severe = hazards
            .Where(item => item.Hazard.Severity is HazardSeverity.High or HazardSeverity.Critical)
            .ToList();
        if (severe.Count > 0)
        {
            var verified = severe.Count(item => item.Hazard.Stage == HazardStage.Verified);
            Add(
                verified > 0 ? DrivingLevel.Danger : DrivingLevel.Care,
                $"{Count(severe.Count, "severe hazard")} reported on the way, {verified} verified. "
                + $"The first is after {Km(severe[0].AtKm)}.");
        }

        if (hazards.Count > severe.Count)
        {
            Add(
                DrivingLevel.Care,
                $"{Count(hazards.Count - severe.Count, "less severe hazard")} reported on the way.");
        }

        if (hazards.FirstOrDefault(item => item.RainExpected) is { } flood)
        {
            Add(
                flood.Hazard.Stage == HazardStage.Verified ? DrivingLevel.Danger : DrivingLevel.Care,
                $"Flooding is reported after {Km(flood.AtKm)}, and heavy rain is expected there. "
                + "Never drive through moving water.");
        }

        var storm = weather.FirstOrDefault(stop =>
            stop.Condition is WeatherCondition.Thunderstorm or WeatherCondition.HeavyRain);
        if (storm is not null)
        {
            var what = storm.Condition == WeatherCondition.Thunderstorm
                ? "A thunderstorm"
                : "Heavy rain";
            Add(DrivingLevel.Danger, $"{what} is expected {When(storm)}. Consider leaving later.");
        }
        else if (weather.FirstOrDefault(stop =>
            stop.Condition is WeatherCondition.Rain or WeatherCondition.Drizzle) is { } rain)
        {
            Add(DrivingLevel.Care, $"Rain is expected {When(rain)}. The road may be slippery.");
        }

        if (weather.FirstOrDefault(stop => stop.Condition == WeatherCondition.Fog) is { } fog)
        {
            Add(DrivingLevel.Care, $"Fog is expected {When(fog)}. Use dipped headlights.");
        }
        else if (weather.Where(stop => stop.VisibilityKm < 4).MinBy(stop => stop.VisibilityKm) is { } dim)
        {
            Add(
                dim.VisibilityKm < 1 ? DrivingLevel.Danger : DrivingLevel.Care,
                $"You may see only {Km(dim.VisibilityKm!.Value)} ahead {When(dim)}. Use dipped headlights.");
        }

        if (weather.MaxBy(stop => stop.GustsKmh) is { GustsKmh: >= 40 } windy)
        {
            Add(
                windy.GustsKmh >= 60 ? DrivingLevel.Danger : DrivingLevel.Care,
                $"Wind gusts of {windy.GustsKmh:0} km/h are expected {When(windy)}. "
                + "Take care on bridges and motorcycles.");
        }

        if (mode is TripMode.Bicycle or TripMode.Walk
            && weather.MaxBy(stop => stop.FeelsLikeC ?? 0) is { FeelsLikeC: >= 38 } hot)
        {
            Add(
                DrivingLevel.Care,
                $"It will feel like {hot.FeelsLikeC:0}°C {When(hot)}. Drink often and rest in the shade.");
        }

        if (DarkParts(leaveAt, route.Minutes) > 0)
        {
            Add(
                DrivingLevel.Care,
                "Part of this trip is in the dark, when potholes and people are harder to see.");
        }

        if (mode is TripMode.Bicycle or TripMode.Walk)
        {
            if (route.Minutes > 120)
            {
                Add(DrivingLevel.Care, "This is a long way without a vehicle. Carry water and plan rests.");
            }
        }
        else if (route.Minutes > 120)
        {
            Add(DrivingLevel.NoWarning, "Plan a break at least every 2 hours.");
        }

        if (route.HasFerry)
        {
            Add(DrivingLevel.Care, "The route uses a ferry. Check that it is running before you leave.");
        }

        if (route.HasToll)
        {
            Add(DrivingLevel.NoWarning, "The route uses a toll road.");
        }

        IReadOnlyList<TripFinding> ordered = [.. findings.OrderByDescending(finding => finding.Level)];
        return new TripReport(
            ordered.Count > 0 ? ordered[0].Level : DrivingLevel.NoWarning,
            ordered);
    }

    /// <summary>
    /// The first full hour in the next 12 without dangerous weather on the way. Only when
    /// there is some now, and never a start that puts more of the trip in the dark.
    /// </summary>
    /// <param name="weatherAt">The weather on the way for a start at that time. Null when it is not known.</param>
    public static string? LeaveTip(
        double minutes,
        DateTimeOffset leaveAt,
        Func<DateTimeOffset, IReadOnlyList<TripWeather>?> weatherAt)
    {
        if (weatherAt(leaveAt)?.FirstOrDefault(IsDangerous) is not { WholeDay: false } danger)
        {
            return null;
        }

        var darkNow = DarkParts(leaveAt, minutes);
        var local = leaveAt.ToOffset(Nigeria);
        var hour = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, Nigeria);
        for (var later = 1; later <= 12; later++)
        {
            var start = hour.AddHours(later);
            // Ten minutes from now is hardly another time
            if (start - leaveAt < TimeSpan.FromMinutes(30) || DarkParts(start, minutes) > darkNow)
            {
                continue;
            }

            // The forecast for a whole day can't tell one hour from another
            if (weatherAt(start) is { } weather
                && !weather.Any(stop => stop.WholeDay || IsDangerous(stop)))
            {
                var what = danger.Condition switch
                {
                    WeatherCondition.Thunderstorm => "thunderstorm",
                    WeatherCondition.HeavyRain => "heavy rain",
                    _ => danger.VisibilityKm < 1 ? "poor visibility" : "very strong wind"
                };
                var day = start.Date == local.Date ? "" : " tomorrow";
                return $"If you leave around {start.ToString("HH:mm", CultureInfo.InvariantCulture)}{day}, "
                    + $"you may miss the {what}. Forecasts can change, so check again before you go.";
            }
        }

        return null;
    }

    /// <summary>
    /// What a traveller should hear about the rest of the way. Null when nothing is new, or
    /// not serious enough to take attention from the road.
    /// </summary>
    public static string? News(IReadOnlyList<TripHazard> fresh, TripWeather? danger)
    {
        var news = new List<string>();
        var severe = fresh.Where(RouteRules.IsSevere).ToList();
        if (severe.Count == 1)
        {
            var (atKm, hazard, _) = severe[0];
            var name = $"{hazard.Severity} {hazard.Category}".ToLowerInvariant();
            var verified = hazard.Stage == HazardStage.Verified ? "verified" : "not verified";
            news.Add($"New on your route: {name} in {Km(atKm)}, {verified}.");
        }
        else if (severe.Count > 1)
        {
            news.Add($"New on your route: {severe.Count} severe hazards. The first is in {Km(severe[0].AtKm)}.");
        }

        if (danger is not null)
        {
            var what = danger.Condition switch
            {
                WeatherCondition.Thunderstorm => "A thunderstorm",
                WeatherCondition.HeavyRain => "Heavy rain",
                _ => danger.VisibilityKm < 1 ? "Very poor visibility" : "Very strong wind"
            };
            news.Add($"{what} is now expected {(danger.AtKm < 1 ? "where you are" : $"in {Km(danger.AtKm)}")}.");
        }

        return news.Count > 0 ? string.Join(" ", news) : null;
    }

    public static bool IsDangerous(TripWeather stop) => stop.Level == DrivingLevel.Danger;

    /// <summary>
    /// How many moments, half an hour apart, are in the dark. Nigeria is close to the
    /// equator: light from about 6 to 19, all year.
    /// </summary>
    private static int DarkParts(DateTimeOffset leaveAt, double minutes)
    {
        var dark = 0;
        for (var passed = 0.0; ; passed = Math.Min(passed + 30, minutes))
        {
            if (leaveAt.AddMinutes(passed).ToOffset(Nigeria).Hour is < 6 or >= 19)
            {
                dark++;
            }

            if (passed >= minutes)
            {
                return dark;
            }
        }
    }

    private static string When(TripWeather stop)
    {
        var time = stop.Time.ToOffset(Nigeria);
        var moment = stop.WholeDay
            ? $"on {time.ToString("dddd", CultureInfo.InvariantCulture)}"
            : $"around {time.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        return stop.AtKm < 1 ? $"{moment}, at the start" : $"{moment}, {Km(stop.AtKm)} into the trip";
    }

    private static string Km(double km) =>
        string.Create(CultureInfo.InvariantCulture, $"{km:0.#} km");

    private static string Count(int count, string thing) =>
        count == 1 ? $"1 {thing}" : $"{count} {thing}s";
}
