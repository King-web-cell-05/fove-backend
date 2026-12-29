using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Trips;
using fove_backend.DTOs.Weather;
using fove_backend.Models;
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

        var leaveAt = clock.GetUtcNow();
        var lines = found.Select(item => (Route: item, Line: new RouteLine(item.Shape))).ToList();
        var forecasts = await FindForecastsAsync(lines.Select(item => item.Line), cancellationToken);

        // One after the other, because they share a database connection
        var compared = new List<(Route Route, IReadOnlyList<TripHazard> Hazards, IReadOnlyList<TripWeather>? Weather)>();
        foreach (var (item, itsLine) in lines)
        {
            compared.Add(await ExamineAsync(item, itsLine, forecasts, leaveAt, userId, cancellationToken));
        }

        var (options, reason) = RouteRules.Compare(mode, compared);

        var id = options.Any(option => option.Id == request.RouteId) ? request.RouteId : options[0].Id;
        var (route, onTheWay, _) = compared.Single(item => item.Route.Id == id);
        var line = lines.Single(item => item.Route.Id == id).Line;
        var weatherNow = WeatherOn(line, forecasts, leaveAt, route.Minutes);
        var forecast = await AddTownsAsync(line, weatherNow, cancellationToken);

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
            weatherNow.Contains(null),
            TripRules.For(mode, route, leaveAt, onTheWay, forecast),
            route.Id,
            options,
            reason,
            TripRules.LeaveTip(
                route.Minutes,
                leaveAt,
                start => WeatherOn(line, forecasts, start, route.Minutes) is var stops && stops.Contains(null)
                    ? null
                    : [.. stops.OfType<TripWeather>()])));
    }

    /// <summary>
    /// What is new on the rest of the way for someone who is travelling. The shared route
    /// service is only asked when there is news.
    /// </summary>
    public async Task<AheadResponse> LookAheadAsync(
        AheadRequest request,
        string userId,
        CancellationToken cancellationToken)
    {
        var mode = request.Mode!.Value;
        var now = clock.GetUtcNow();
        var line = new RouteLine(request.Shape!);
        var current = new Route(request.Minutes!.Value, line.Km, false, false, request.Shape!, [], []);
        var forecasts = await FindForecastsAsync([line], cancellationToken);
        var (_, onTheWay, sky) = await ExamineAsync(current, line, forecasts, now, userId, cancellationToken);

        // Without the forecast, keep what the traveller knows
        var level = sky?.Max(stop => stop.Level) ?? request.KnownWeather;
        var news = TripRules.News(
            [.. onTheWay.Where(item => !request.Known.Contains(item.Hazard.Id))],
            request.KnownWeather == DrivingLevel.Danger
                ? null
                : sky?.FirstOrDefault(stop => TripRules.IsDangerous(stop) && !stop.WholeDay));
        if (news is null)
        {
            return new AheadResponse(onTheWay, level, null, null);
        }

        var (_, found) = await routes.FindAsync(
            request.From!,
            request.To!,
            mode,
            cancellationToken,
            request.Heading);
        var lines = found.Select(item => (Route: item, Line: new RouteLine(item.Shape))).ToList();
        var theirForecasts = await FindForecastsAsync(lines.Select(item => item.Line), cancellationToken);
        var others = new List<(Route Route, IReadOnlyList<TripHazard> Hazards, IReadOnlyList<TripWeather>? Weather)>();
        foreach (var (item, itsLine) in lines)
        {
            others.Add(await ExamineAsync(item, itsLine, theirForecasts, now, userId, cancellationToken));
        }

        if (RouteRules.Offer(mode, (current, onTheWay, sky), others) is not var (route, reason))
        {
            return new AheadResponse(onTheWay, level, news, null);
        }

        var (_, hazardsThere, skyThere) = others.Single(item => item.Route == route);
        return new AheadResponse(onTheWay, level, news, new RouteOffer(
            new TripResponse(
                mode,
                route.Minutes,
                route.Km,
                now,
                now.AddMinutes(route.Minutes),
                route.Shape,
                route.Roads,
                route.Steps,
                hazardsThere,
                skyThere ?? [],
                skyThere is null,
                TripRules.For(mode, route, now, hazardsThere, skyThere ?? []),
                route.Id,
                [],
                RouteReason: null,
                LeaveTip: null),
            reason));
    }

    /// <summary>The weather is null when it is missing for part of the route.</summary>
    private async Task<(Route Route, IReadOnlyList<TripHazard> Hazards, IReadOnlyList<TripWeather>? Weather)> ExamineAsync(
        Route route,
        RouteLine line,
        Dictionary<(double, double), WeatherResponse?> forecasts,
        DateTimeOffset leaveAt,
        string userId,
        CancellationToken cancellationToken)
    {
        var onRoute = await FindHazardsAsync(line, userId, cancellationToken);
        var stops = WeatherOn(line, forecasts, leaveAt, route.Minutes);
        return (
            route,
            [.. onRoute.Select(hazard => hazard with
            {
                RainExpected = RainsOnFlood(hazard, line, forecasts, leaveAt, route.Minutes)
            })],
            stops.Contains(null) ? null : [.. stops.OfType<TripWeather>()]);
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

    /// <summary>The start, the end, and about every 60 km between them.</summary>
    private static IEnumerable<(double Km, double Lat, double Lng)> SpotsOn(RouteLine line)
    {
        var parts = Math.Clamp((int)Math.Round(line.Km / 60), 1, 7);
        return Enumerable.Range(0, parts + 1).Select(index =>
        {
            var km = line.Km * index / parts;
            var (lat, lng) = line.At(km);
            return (km, lat, lng);
        });
    }

    /// <summary>The weather service knows areas of about 11 km, so more detail is no use.</summary>
    private static (double, double) AreaOf(double lat, double lng) => (Math.Round(lat, 1), Math.Round(lng, 1));

    /// <summary>Asks once for each area, because routes share their start, their end and more.</summary>
    private async Task<Dictionary<(double, double), WeatherResponse?>> FindForecastsAsync(
        IEnumerable<RouteLine> lines,
        CancellationToken cancellationToken)
    {
        var found = await Task.WhenAll(lines
            .SelectMany(SpotsOn)
            .DistinctBy(spot => AreaOf(spot.Lat, spot.Lng))
            .Select(async spot => (
                Area: AreaOf(spot.Lat, spot.Lng),
                Weather: await weather.GetAsync(spot.Lat, spot.Lng, cancellationToken))));
        return found.ToDictionary(item => item.Area, item => item.Weather);
    }

    /// <summary>The weather at each spot, at the time the traveller gets there. Null where it is not known.</summary>
    private static List<TripWeather?> WeatherOn(
        RouteLine line,
        Dictionary<(double, double), WeatherResponse?> forecasts,
        DateTimeOffset leaveAt,
        double minutes) =>
        [.. SpotsOn(line).Select(spot => forecasts[AreaOf(spot.Lat, spot.Lng)] is { } answer
            ? At(answer, spot.Km, leaveAt.AddMinutes(minutes * spot.Km / line.Km))
            : null)];

    private async Task<IReadOnlyList<TripWeather>> AddTownsAsync(
        RouteLine line,
        List<TripWeather?> stops,
        CancellationToken cancellationToken)
    {
        var named = await Task.WhenAll(SpotsOn(line).Select(async (spot, index) =>
            // The traveller already knows the names of both ends
            stops[index] is not { } stop || index == 0 || index == stops.Count - 1
                ? stops[index]
                : stop with { Town = await places.TownAsync(spot.Lat, spot.Lng, cancellationToken) }));
        return [.. named.OfType<TripWeather>()];
    }

    /// <summary>True for a flood when heavy rain is expected there before the traveller arrives.</summary>
    private static bool RainsOnFlood(
        TripHazard item,
        RouteLine line,
        Dictionary<(double, double), WeatherResponse?> forecasts,
        DateTimeOffset leaveAt,
        double minutes)
    {
        if (item.Hazard.Category != HazardCategory.Flooding)
        {
            return false;
        }

        var spot = SpotsOn(line).MinBy(spot => Math.Abs(spot.Km - item.AtKm));
        var arrival = leaveAt.AddMinutes(minutes * item.AtKm / line.Km);
        return forecasts[AreaOf(spot.Lat, spot.Lng)] is { } answer
            && (IsHeavy(answer.Condition)
                || answer.Hours.Any(hour => hour.Time <= arrival.AddMinutes(30) && IsHeavy(hour.Condition)));

        static bool IsHeavy(WeatherCondition condition) =>
            condition is WeatherCondition.HeavyRain or WeatherCondition.Thunderstorm;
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
