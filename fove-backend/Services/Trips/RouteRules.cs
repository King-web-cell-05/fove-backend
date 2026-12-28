using System.Globalization;
using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Trips;
using fove_backend.Models;

namespace fove_backend.Services.Trips;

/// <summary>
/// Compares routes by time and by the hazards people reported. Fixed rules, so that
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
    /// <param name="found">Every route with the open hazards on it.</param>
    public static (IReadOnlyList<RouteOption> Options, string? Reason) Compare(
        TripMode mode,
        IReadOnlyList<(Route Route, IReadOnlyList<TripHazard> Hazards)> found)
    {
        var quickest = found.Min(item => item.Route.Minutes);
        var routes = found
            .Where(item => !IsTooSlow(item.Route.Minutes, quickest))
            .Select(item => new Candidate(
                item.Route,
                item.Hazards.Count,
                item.Hazards.Count(IsSevere),
                item.Hazards.Count(hazard => hazard.Hazard.Stage == HazardStage.Verified),
                item.Hazards.Sum(hazard => DelayWorth(mode, hazard))))
            .OrderBy(item => item.Route.Minutes)
            .ToList();

        var fastest = routes[0];
        var best = routes
            .Where(item => item.Route.Minutes - quickest <= MostExtra(quickest))
            .MinBy(item => item.Route.Minutes + item.Danger)!;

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
                FewestHazards: differ && item.Hazards == fewest && item.Danger <= calmest))];

        return (options, routes.Count == 1 ? null : Explain(best, fastest, routes));
    }

    private sealed record Candidate(Route Route, int Hazards, int Severe, int Verified, double Danger);

    private static bool IsSevere(TripHazard item) =>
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
        if (all.All(item => item.Hazards == 0))
        {
            return "The fastest. No hazards are reported on these routes, but that doesn't mean they are safe.";
        }

        if (best == fastest)
        {
            var calmer = all.MinBy(item => item.Danger)!;
            if (calmer.Danger >= best.Danger)
            {
                return all.All(item => item == best || item.Hazards > best.Hazards)
                    ? "The fastest, with the fewest known hazards."
                    : "The fastest. The other routes are no better for known hazards.";
            }

            return $"The fastest. Another route has {Better(calmer, best)}, "
                + $"but takes {Minutes(calmer.Route.Minutes - best.Route.Minutes)} longer.";
        }

        return $"{Minutes(best.Route.Minutes - fastest.Route.Minutes)} longer than the fastest route, "
            + $"with {Better(best, fastest)}.";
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
