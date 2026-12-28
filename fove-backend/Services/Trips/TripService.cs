using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Trips;
using fove_backend.DTOs.Weather;
using fove_backend.Services.Places;
using fove_backend.Services.Weather;

namespace fove_backend.Services.Trips;

public class TripService(
    RouteService routes,
    HazardMapService hazards,
    IWeatherService weather,
    PlaceSearchService places,
    TimeProvider clock)
{
    // Pins are placed by hand, so a hazard is rarely exactly on the line
    public const double BesideKm = 0.075;
    private const int MaxHazardsChecked = 5000;

    public async Task<(RouteStatus Status, TripResponse? Trip)> PlanAsync(
        TripRequest request,
        string userId,
        CancellationToken cancellationToken)
    {
        var mode = request.Mode!.Value;
        var (status, found) = await routes.FindAsync(
            request.From!,
            request.To!,
            mode,
            cancellationToken);
        if (found.Count == 0)
        {
            return (status, null);
        }

        // One after the other, because they share a database connection
        var compared = new List<(Route Route, IReadOnlyList<TripHazard> Hazards)>();
        foreach (var item in found)
        {
            compared.Add((item, await FindHazardsAsync(new RouteLine(item.Shape), userId, cancellationToken)));
        }

        var (options, reason) = RouteRules.Compare(mode, compared);

        // Only the chosen route gets the weather, which comes from a shared free service
        var id = options.Any(option => option.Id == request.RouteId) ? request.RouteId : options[0].Id;
        var (route, onTheWay) = compared.Single(item => item.Route.Id == id);

        var leaveAt = clock.GetUtcNow();
        var line = new RouteLine(route.Shape);
        var (forecast, incomplete) = await FindWeatherAsync(
            line,
            leaveAt,
            route.Minutes,
            cancellationToken);

        return (status, new TripResponse(
            mode,
            route.Minutes,
            route.Km,
            leaveAt,
            leaveAt.AddMinutes(route.Minutes),
            route.Shape,
            route.Roads,
            route.Steps,
            onTheWay,
            forecast,
            incomplete,
            TripRules.For(mode, route, leaveAt, onTheWay, forecast),
            route.Id,
            options,
            reason));
    }

    private async Task<IReadOnlyList<TripHazard>> FindHazardsAsync(
        RouteLine line,
        string userId,
        CancellationToken cancellationToken)
    {
        const double margin = 0.001;
        var (south, west, north, east) = line.Bounds;
        var area = new MapQuery
        {
            South = south - margin,
            West = west - margin,
            North = north + margin,
            East = east + margin
        };
        var found = await hazards.FindAsync(area, userId, cancellationToken, MaxHazardsChecked);

        return [.. found.Hazards
            .Select(hazard => (Hazard: hazard, Spot: line.Nearest(hazard.Latitude, hazard.Longitude)))
            .Where(item => item.Spot.AwayKm <= BesideKm)
            .OrderBy(item => item.Spot.AtKm)
            .Select(item => new TripHazard(item.Spot.AtKm, item.Hazard))];
    }

    /// <summary>The weather at a few points, at the time the traveller gets there.</summary>
    private async Task<(IReadOnlyList<TripWeather> Stops, bool Incomplete)> FindWeatherAsync(
        RouteLine line,
        DateTimeOffset leaveAt,
        double minutes,
        CancellationToken cancellationToken)
    {
        // The start, the end, and about every 60 km between them
        var parts = Math.Clamp((int)Math.Round(line.Km / 60), 1, 7);

        var stops = await Task.WhenAll(Enumerable.Range(0, parts + 1).Select(async index =>
        {
            var share = (double)index / parts;
            var km = line.Km * share;
            var (lat, lng) = line.At(km);
            var answer = await weather.GetAsync(lat, lng, cancellationToken);
            if (answer is null
                || At(answer, km, leaveAt.AddMinutes(minutes * share)) is not { } stop)
            {
                return null;
            }

            // The traveller already knows the names of both ends
            return index == 0 || index == parts
                ? stop
                : stop with { Town = await places.TownAsync(lat, lng, cancellationToken) };
        }));

        return ([.. stops.OfType<TripWeather>()], stops.Contains(null));
    }

    private static TripWeather? At(WeatherResponse weather, double km, DateTimeOffset time)
    {
        var hour = weather.Hours.MinBy(hour => (hour.Time - time).Duration());
        if (hour is null || time <= weather.UpdatedAt.AddMinutes(30))
        {
            return new TripWeather(
                km,
                Town: null,
                time,
                weather.Condition,
                weather.TemperatureC,
                weather.FeelsLikeC,
                RainChance: null,
                weather.RainMm,
                weather.WindKmh,
                weather.GustsKmh,
                weather.VisibilityKm,
                weather.Humidity,
                WholeDay: false,
                LevelOf(weather.Condition, weather.VisibilityKm, weather.GustsKmh));
        }

        if ((hour.Time - time).Duration() <= TimeSpan.FromHours(1))
        {
            return new TripWeather(
                km,
                Town: null,
                time,
                hour.Condition,
                hour.TemperatureC,
                hour.FeelsLikeC,
                hour.RainChance,
                hour.RainMm,
                hour.WindKmh,
                hour.GustsKmh,
                hour.VisibilityKm,
                hour.Humidity,
                WholeDay: false,
                LevelOf(hour.Condition, hour.VisibilityKm, hour.GustsKmh));
        }

        // Each day starts at midnight in Nigeria
        var day = weather.Days.LastOrDefault(day => day.Date <= time);
        return day is null || time >= day.Date.AddDays(1)
            ? null
            : new TripWeather(
                km,
                Town: null,
                time,
                day.Condition,
                day.HighC,
                FeelsLikeC: null,
                day.RainChance,
                day.RainMm,
                WindKmh: null,
                day.GustsKmh,
                VisibilityKm: null,
                Humidity: null,
                WholeDay: true,
                LevelOf(day.Condition, null, day.GustsKmh));
    }

    private static DrivingLevel LevelOf(
        WeatherCondition condition,
        double? visibilityKm,
        double gustsKmh) =>
        DrivingRules.For(condition, visibilityKm, gustsKmh, []).Level;
}
