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

        if (IsPartlyDark(leaveAt, route.Minutes))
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

    /// <summary>Nigeria is close to the equator: light from about 6 to 19, all year.</summary>
    private static bool IsPartlyDark(DateTimeOffset leaveAt, double minutes)
    {
        for (var passed = 0.0; ; passed = Math.Min(passed + 30, minutes))
        {
            if (leaveAt.AddMinutes(passed).ToOffset(Nigeria).Hour is < 6 or >= 19)
            {
                return true;
            }

            if (passed >= minutes)
            {
                return false;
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
