using System.Globalization;
using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Trips;
using fove_backend.DTOs.Weather;
using fove_backend.Models;

namespace fove_backend.Services.Trips;

/// <summary>
/// Compares routes by time, reported hazards and expected weather. Fixed rules, so that
/// every recommendation can be explained. FOVE only knows what was reported, so no
/// route is ever called safe.
/// </summary>
public static class RouteRules
{
    /// <summary>A route this much slower than the fastest is not worth showing.</summary>
    private static bool IsTooSlow(double minutes, double fastest) => minutes > fastest * 1.5 + 5;

    /// <summary>How much longer a recommended route may take, in minutes.</summary>
    private static double MostExtra(double fastest) => Math.Min(60, Math.Max(10, fastest * 0.3));

    /// <summary>The routes worth showing, the recommended one first, then the fastest.</summary>
    /// <param name="found">
    /// Every route with the open hazards on it, and the weather at evenly spaced points from
    /// start to end. Without weather for all of them, it is left out of the comparison.
    /// </param>
    public static (IReadOnlyList<RouteOption> Options, string? Reason) Compare(
        TripMode mode,
        IReadOnlyList<(Route Route, IReadOnlyList<TripHazard> Hazards, IReadOnlyList<TripWeather>? Weather)> found)
    {
        var weatherKnown = found.All(item => item.Weather is { Count: > 0 });
        var quickest = found.Min(item => item.Route.Minutes);
        var routes = found
            .Where(item => !IsTooSlow(item.Route.Minutes, quickest))
            .Select(item => Measure(mode, item, weatherKnown))
            .OrderBy(item => item.Route.Minutes)
            .ToList();

        var fastest = routes[0];
        var best = routes
            .Where(item => item.Route.Minutes - quickest <= MostExtra(quickest))
            .MinBy(item => item.Total)!;

        var fewest = routes.Min(item => item.Hazards);
        var calmest = routes.Min(item => item.Danger);
        var differ = routes.Any(item => item.Hazards > fewest);

        IReadOnlyList<RouteOption> options = [.. routes
            .OrderByDescending(item => item == best)
            .Select(item => new RouteOption(
                item.Route.Id,
                item.Route.Minutes,
                item.Route.Km,
                item.Route.Shape,
                Via(item.Route, routes),
                item.Hazards,
                item.Severe,
                item.Verified,
                Recommended: item == best,
                Fastest: item == fastest,
                // One deep pothole can be worse than two small ones. Then no route gets this name.
                FewestHazards: differ && item.Hazards == fewest && item.Danger <= calmest,
                item.WorstWeather?.Condition,
                item.WorstWeather?.Level))];

        return (options, routes.Count == 1 ? null : Explain(best, fastest, routes));
    }

    /// <summary>A change of plan while driving must be worth at least this many minutes.</summary>
    private const double WorthChanging = 5;

    /// <summary>
    /// Another route for someone who is already on the way. Null unless it is clearly better
    /// for hazards or weather: a route that is only faster is not worth a distraction.
    /// </summary>
    public static (Route Route, string Reason)? Offer(
        TripMode mode,
        (Route Route, IReadOnlyList<TripHazard> Hazards, IReadOnlyList<TripWeather>? Weather) current,
        IReadOnlyList<(Route Route, IReadOnlyList<TripHazard> Hazards, IReadOnlyList<TripWeather>? Weather)> others)
    {
        var weatherKnown = others.Append(current).All(item => item.Weather is { Count: > 0 });
        var now = Measure(mode, current, weatherKnown);
        var best = others
            .Select(item => Measure(mode, item, weatherKnown))
            .Where(item => item.Route.Minutes - now.Route.Minutes <= MostExtra(now.Route.Minutes))
            .MinBy(item => item.Total);
        if (best is null
            || now.Total - best.Total < WorthChanging
            || best.Danger + best.Weather >= now.Danger + now.Weather)
        {
            return null;
        }

        var extra = best.Route.Minutes - now.Route.Minutes;
        var time = extra >= 1 ? $"is {Minutes(extra)} longer"
            : extra <= -1 ? $"is {Minutes(-extra)} faster"
            : "takes about as long";
        var reason = $"Another route {time}, with {Gains(best, now)}.";
        return (best.Route, best.Danger > now.Danger ? $"{reason} Your route has {Better(now, best)}." : reason);
    }

    private sealed record Candidate(
        Route Route,
        int Hazards,
        int Severe,
        int Verified,
        double Danger,
        double Weather,
        TripWeather? WorstWeather)
    {
        public double Total => Route.Minutes + Danger + Weather;
    }

    private static Candidate Measure(
        TripMode mode,
        (Route Route, IReadOnlyList<TripHazard> Hazards, IReadOnlyList<TripWeather>? Weather) item,
        bool weatherKnown) => new(
            item.Route,
            item.Hazards.Count,
            item.Hazards.Count(IsSevere),
            item.Hazards.Count(hazard => hazard.Hazard.Stage == HazardStage.Verified),
            item.Hazards.Sum(hazard => DelayWorth(mode, hazard)),
            weatherKnown ? WeatherWorth(mode, item.Route.Minutes, item.Weather!) : 0,
            weatherKnown ? Worst(item.Weather!) : null);

    private static TripWeather Worst(IReadOnlyList<TripWeather> weather) =>
        weather.OrderByDescending(stop => stop.Level).ThenByDescending(stop => stop.Condition).First();

    /// <summary>
    /// How many minutes of detour it is worth to avoid this weather. Dangerous weather makes
    /// the time in it count 40% more, and weather that needs care 10%.
    /// </summary>
    private static double WeatherWorth(TripMode mode, double minutes, IReadOnlyList<TripWeather> weather)
    {
        var worth = 0.0;
        for (var i = 0; i < weather.Count; i++)
        {
            var stop = weather[i];
            // Each point stands for the road halfway to the points beside it
            var share = weather.Count == 1 ? 1
                : (i == 0 || i == weather.Count - 1 ? 0.5 : 1) / (weather.Count - 1);
            var extra = stop.Level switch
            {
                DrivingLevel.Danger => 0.4,
                DrivingLevel.Care => 0.1,
                _ => 0
            };

            // The day's worst weather may come at another hour
            worth += minutes * share * (stop.WholeDay ? extra / 2 : extra);
        }

        // No roof
        return mode is TripMode.Motorcycle or TripMode.Bicycle or TripMode.Walk ? worth * 2 : worth;
    }

    public static bool IsSevere(TripHazard item) =>
        item.Hazard.Severity is HazardSeverity.High or HazardSeverity.Critical;

    /// <summary>How many minutes of detour it is worth to avoid this hazard.</summary>
    private static double DelayWorth(TripMode mode, TripHazard item)
    {
        var minutes = item.Hazard.Severity switch
        {
            HazardSeverity.Critical => 15.0,
            HazardSeverity.High => 6,
            HazardSeverity.Moderate => 2,
            _ => 0.5
        };

        // Nobody checked it, or people say that it is gone
        if (item.Hazard.Stage != HazardStage.Verified || item.Hazard.MayBeFixed)
        {
            minutes /= 2;
        }

        // More water on a road that already floods
        if (item.RainExpected)
        {
            minutes *= 2;
        }

        // Someone on foot can step around most of them
        return mode == TripMode.Walk ? minutes / 2 : minutes;
    }

    /// <summary>The longest road that only this route uses.</summary>
    private static string? Via(Route route, List<Candidate> all)
    {
        var elsewhere = all
            .Where(item => item.Route != route)
            .SelectMany(item => item.Route.Roads)
            .Select(road => road.Name)
            .ToHashSet();
        return route.Roads.FirstOrDefault(road => !elsewhere.Contains(road.Name))?.Name;
    }

    private static string Explain(Candidate best, Candidate fastest, List<Candidate> all)
    {
        const string noReports =
            "No hazards are reported on these routes, but that doesn't mean they are safe.";
        var nothingReported = all.All(item => item.Hazards == 0);

        if (best == fastest)
        {
            // Less than a minute's worth is not a difference anyone would notice
            var weather = all.Any(item => best.Weather - item.Weather >= 1)
                ? " Another route may have better weather, but not enough to make up for the rest."
                : "";
            if (nothingReported)
            {
                return $"The fastest. {noReports}{weather}";
            }

            var calmer = all.MinBy(item => item.Danger)!;
            if (calmer.Danger >= best.Danger)
            {
                return (all.All(item => item == best || item.Hazards > best.Hazards)
                    ? "The fastest, with the fewest known hazards."
                    : "The fastest. The other routes are no better for known hazards.") + weather;
            }

            return $"The fastest. Another route has {Better(calmer, best)}, "
                + $"but takes {Minutes(calmer.Route.Minutes - best.Route.Minutes)} longer.{weather}";
        }

        var reason = $"{Minutes(best.Route.Minutes - fastest.Route.Minutes)} longer than the fastest route, "
            + $"with {Gains(best, fastest)}.";
        return nothingReported ? $"{reason} {noReports}"
            : best.Danger > fastest.Danger ? $"{reason} The fastest route has {Better(fastest, best)}."
            : reason;
    }

    private static string Gains(Candidate best, Candidate other)
    {
        var gains = new List<string>();
        if (best.Danger < other.Danger)
        {
            gains.Add(Better(best, other));
        }

        if (gains.Count == 0 || other.Weather - best.Weather >= 1)
        {
            gains.Add("better weather expected");
        }

        return string.Join(" and ", gains);
    }

    private static string Better(Candidate calmer, Candidate other)
    {
        if (other.Severe > calmer.Severe)
        {
            return Fewer(other.Severe - calmer.Severe, "severe hazard");
        }

        if (other.Hazards > calmer.Hazards)
        {
            return Fewer(other.Hazards - calmer.Hazards, "known hazard");
        }

        return other.Verified > calmer.Verified
            ? Fewer(other.Verified - calmer.Verified, "verified hazard")
            : "less serious known hazards";
    }

    private static string Fewer(int count, string thing) =>
        count == 1 ? $"1 fewer {thing}" : $"{count} fewer {thing}s";

    private static string Minutes(double minutes) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, Math.Round(minutes)):0} min");
}
