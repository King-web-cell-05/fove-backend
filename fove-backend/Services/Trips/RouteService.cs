using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using fove_backend.DTOs.Places;
using fove_backend.DTOs.Trips;
using fove_backend.Services.Places;
using Microsoft.Extensions.Caching.Memory;

namespace fove_backend.Services.Trips;

public record Route(
    double Minutes,
    double Km,
    bool HasToll,
    bool HasFerry,
    string Shape,
    IReadOnlyList<RoadPart> Roads,
    IReadOnlyList<TripStep> Steps)
{
    /// <summary>The same road always gets the same id, so a choice can be found again.</summary>
    public string Id { get; } =
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Shape)))[..16];
}

public enum RouteStatus
{
    Found,
    NotPossible,
    Unavailable
}

/// <param name="Routes">Only filled when found. The first is the one the service prefers.</param>
public record RouteResult(RouteStatus Status, IReadOnlyList<Route> Routes)
{
    public RouteResult(RouteStatus status) : this(status, [])
    {
    }
}

/// <summary>
/// Routes from Valhalla, using OpenStreetMap roads. The server only sees two
/// points and a way of travelling, never which user asked.
/// </summary>
public class RouteService(
    HttpClient http,
    IMemoryCache cache,
    ILogger<RouteService> logger)
{
    /// <summary>How many other routes to ask for. Often there are fewer.</summary>
    private const int Alternates = 2;

    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(30);

    // The public server is shared by everyone, so send one question at a time
    // and leave a second between them.
    private static readonly TurnTaker Turns = new(TimeSpan.FromSeconds(1));

    public async Task<RouteResult> FindAsync(
        LocationQuery from,
        LocationQuery to,
        TripMode mode,
        CancellationToken cancellationToken,
        double? heading = null)
    {
        // Nobody publishes bus routes for Nigeria, so a bus follows the roads
        // a car would take.
        var costing = mode switch
        {
            TripMode.Motorcycle => "motorcycle",
            TripMode.Bicycle => "bicycle",
            TripMode.Walk => "pedestrian",
            _ => "auto"
        };

        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"route:{costing}:{from.Latitude:F4},{from.Longitude:F4}:{to.Latitude:F4},{to.Longitude:F4}:{heading:F0}");
        if (cache.TryGetValue(key, out RouteResult? cached))
        {
            return cached!;
        }

        try
        {
            var result = await Turns.RunAsync(
                () => AskAsync(from, to, costing, heading, cancellationToken),
                cancellationToken);
            cache.Keep(key, result, CacheTime);
            return result;
        }
        catch (Exception exception) when (PlaceJson.IsFailure(exception, cancellationToken))
        {
            logger.LogWarning("A route could not be fetched: {Reason}.", PlaceJson.Reason(exception));
            return new RouteResult(RouteStatus.Unavailable);
        }
    }

    private async Task<RouteResult> AskAsync(
        LocationQuery from,
        LocationQuery to,
        string costing,
        double? heading,
        CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(
            "route",
            new
            {
                locations = new object[]
                {
                    heading is { } degrees
                        ? new { lat = from.Latitude, lon = from.Longitude, heading = (int)degrees % 360 }
                        : new { lat = from.Latitude, lon = from.Longitude },
                    new { lat = to.Latitude, lon = to.Longitude }
                },
                costing,
                alternates = Alternates,
                units = "kilometers",
                language = "en-US"
            },
            cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            var problem = await response.Content.ReadFromJsonAsync<Problem>(
                PlaceJson.Options,
                cancellationToken);
            // Too far for this way of travelling, no road nearby, or no connection
            return problem?.ErrorCode is 154 or 170 or 171 or 442
                ? new RouteResult(RouteStatus.NotPossible)
                : throw new JsonException("The route question was refused.");
        }

        response.EnsureSuccessStatusCode();
        var answer = await response.Content.ReadFromJsonAsync<Answer>(
            PlaceJson.Options,
            cancellationToken);
        var first = ToRoute(answer?.Trip)
            ?? throw new JsonException("The route answer was incomplete.");

        return new RouteResult(
            RouteStatus.Found,
            [.. (answer!.Alternates ?? [])
                .Select(other => ToRoute(other.Trip))
                .OfType<Route>()
                .Prepend(first)
                .DistinctBy(route => route.Id)]);
    }

    private static Route? ToRoute(Trip? trip)
    {
        if (trip is not { Summary: { } summary, Legs: [{ Shape: not null, Maneuvers: not null } leg] })
        {
            return null;
        }

        var line = new RouteLine(leg.Shape);
        return new Route(
            summary.Time / 60,
            summary.Length,
            summary.HasToll,
            summary.HasFerry,
            leg.Shape,
            [.. leg.Maneuvers
                .Where(step => step.StreetNames is { Length: > 0 })
                .GroupBy(step => step.StreetNames![0])
                .Select(road =>
                {
                    var longest = road.MaxBy(step => step.Length)!;
                    var (lat, lng) = line.Point(
                        (longest.BeginShapeIndex + longest.EndShapeIndex) / 2);
                    return new RoadPart(road.Key, road.Sum(step => step.Length), lat, lng);
                })
                .OrderByDescending(road => road.Km)
                .Take(6)],
            [.. leg.Maneuvers.Select(step => new TripStep(
                step.Instruction,
                step.Length,
                step.Time / 60,
                step.BeginShapeIndex,
                TurnOf(step.Type)))]);
    }

    // https://valhalla.github.io/valhalla/api/turn-by-turn/api-reference/#maneuver-types
    private static TurnKind TurnOf(int type) => type switch
    {
        1 or 2 or 3 => TurnKind.Start,
        4 or 5 or 6 => TurnKind.Arrive,
        9 or 18 or 20 or 23 => TurnKind.SlightRight,
        10 => TurnKind.Right,
        11 => TurnKind.SharpRight,
        12 or 13 => TurnKind.UTurn,
        14 => TurnKind.SharpLeft,
        15 => TurnKind.Left,
        16 or 19 or 21 or 24 => TurnKind.SlightLeft,
        25 or 37 or 38 => TurnKind.Merge,
        26 or 27 => TurnKind.Roundabout,
        28 or 29 => TurnKind.Ferry,
        _ => TurnKind.Straight
    };

    private sealed record Problem(int ErrorCode);

    private sealed record Answer(Trip? Trip, Alternate[]? Alternates);

    private sealed record Alternate(Trip? Trip);

    private sealed record Trip(Summary? Summary, Leg[]? Legs);

    private sealed record Summary(double Time, double Length, bool HasToll, bool HasFerry);

    private sealed record Leg(string? Shape, Maneuver[]? Maneuvers);

    private sealed record Maneuver(
        int Type,
        string Instruction,
        double Time,
        double Length,
        string[]? StreetNames,
        int BeginShapeIndex,
        int EndShapeIndex);
}
