using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Trips;
using fove_backend.DTOs.Weather;
using fove_backend.Models;
using fove_backend.Services.Trips;
using Microsoft.EntityFrameworkCore;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class RouteChoiceTests : IDisposable
{
    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    // From west to east. The second one goes around through the north.
    private static readonly string Straight = Encode((6.5, 3.3), (6.5, 3.4), (6.5, 3.5));
    private static readonly string Around = Encode((6.5, 3.3), (6.55, 3.4), (6.5, 3.5));

    private static string Encode(params (double Lat, double Lng)[] points)
    {
        var text = new StringBuilder();
        int lastLat = 0, lastLng = 0;
        foreach (var (lat, lng) in points)
        {
            int nextLat = (int)Math.Round(lat * 1e6), nextLng = (int)Math.Round(lng * 1e6);
            Add(nextLat - lastLat);
            Add(nextLng - lastLng);
            (lastLat, lastLng) = (nextLat, nextLng);
        }

        return text.ToString();

        void Add(int change)
        {
            var value = change < 0 ? ~(change << 1) : change << 1;
            for (; value >= 32; value >>= 5)
            {
                text.Append((char)((32 | (value & 31)) + 63));
            }

            text.Append((char)(value + 63));
        }
    }

    private static object Trip(string shape, double minutes, string road) => new
    {
        summary = new { time = minutes * 60, length = 22.0 },
        legs = new[]
        {
            new
            {
                shape,
                maneuvers = new[] { new { instruction = "Go.", length = 22.0, street_names = new[] { road } } }
            }
        }
    };

    private void ServiceSays(double straight = 40, double around = 46) =>
        _api.Routes.Says(JsonSerializer.Serialize(new
        {
            trip = Trip(Straight, straight, "Short Road"),
            alternates = new object[]
            {
                new { trip = Trip(Around, around, "Ring Road") },
                // Broken and repeated answers must not become choices
                new { trip = new { } },
                new { trip = Trip(Straight, straight, "Short Road") }
            }
        }));

    private async Task AddHazard(
        double latitude,
        HazardSeverity severity = HazardSeverity.Critical,
        HazardStatus status = HazardStatus.Verified) =>
        await _api.QueryAsync(async db =>
        {
            db.Hazards.Add(new Hazard
            {
                Id = Guid.CreateVersion7(), CategoryId = 1, Severity = severity, Status = status,
                Latitude = latitude, Longitude = 3.4
            });
            return await db.SaveChangesAsync();
        });

    private static object Request(string? routeId = null) => new
    {
        from = new { latitude = 6.5, longitude = 3.3, name = "Home" },
        to = new { latitude = 6.5, longitude = 3.5, name = "Work" },
        mode = "Car",
        routeId,
        name = "To work",
        alerts = true
    };

    private static async Task<JsonElement> Plan(HttpClient client, string? routeId = null)
    {
        var response = await client.PostAsJsonAsync("/api/trips", Request(routeId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Text(JsonElement item, string name) => item.GetProperty(name).GetString()!;

    [Fact]
    public async Task A_slightly_longer_route_without_a_critical_hazard_is_recommended()
    {
        ServiceSays();
        await AddHazard(6.5);

        var trip = await Plan(await _api.SignedIn());

        Assert.Equal(Around, Text(trip, "shape"));
        Assert.Equal(46, trip.GetProperty("minutes").GetDouble());
        Assert.Empty(trip.GetProperty("hazards").EnumerateArray());
        Assert.Equal(
            "6 min longer than the fastest route, with 1 fewer severe hazard.",
            Text(trip, "routeReason"));

        var routes = trip.GetProperty("routes");
        Assert.Equal(2, routes.GetArrayLength());
        Assert.Equal(Text(trip, "routeId"), Text(routes[0], "id"));
        Assert.True(routes[0].GetProperty("recommended").GetBoolean());
        Assert.True(routes[0].GetProperty("fewestHazards").GetBoolean());
        Assert.Equal("Ring Road", Text(routes[0], "via"));
        Assert.True(routes[1].GetProperty("fastest").GetBoolean());
        Assert.False(routes[1].GetProperty("recommended").GetBoolean());
        Assert.Equal(1, routes[1].GetProperty("severe").GetInt32());
        Assert.Equal(1, routes[1].GetProperty("verified").GetInt32());
    }

    [Fact]
    public async Task Another_route_can_be_chosen_without_asking_the_service_again()
    {
        ServiceSays();
        await AddHazard(6.5);
        var client = await _api.SignedIn();
        var other = Text((await Plan(client)).GetProperty("routes")[1], "id");

        var trip = await Plan(client, other);

        Assert.Equal(other, Text(trip, "routeId"));
        Assert.Equal(Straight, Text(trip, "shape"));
        Assert.Single(trip.GetProperty("hazards").EnumerateArray());
        Assert.True(trip.GetProperty("routes")[0].GetProperty("recommended").GetBoolean());
        Assert.Single(_api.Routes.Requests);

        // An id that is gone gives the recommended route, and says so
        Assert.Equal(Around, Text(await Plan(client, "0123456789abcdef"), "shape"));
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/trips", Request(new string('a', 33)))).StatusCode);
    }

    [Fact]
    public async Task A_saved_trip_watches_the_chosen_road()
    {
        ServiceSays();
        var client = await _api.SignedIn();
        var routes = (await Plan(client)).GetProperty("routes").EnumerateArray().ToList();
        var around = routes.Single(route => Text(route, "shape") == Around);

        await client.PostAsJsonAsync("/api/saved/trips", Request(Text(around, "id")));
        Assert.Equal(Around, await _api.QueryAsync(db => db.SavedTrips.Select(trip => trip.Shape).SingleAsync()));

        // Older versions of the website send no route
        await client.PostAsJsonAsync("/api/saved/trips", Request());
        Assert.Equal(Straight, await _api.QueryAsync(db => db.SavedTrips.Select(trip => trip.Shape).SingleAsync()));
    }

    private static Route Road(string shape, double minutes) => new(minutes, 10, false, false, shape, [], []);

    private static TripHazard On(HazardSeverity severity, HazardStage stage = HazardStage.Verified) =>
        new(1, new MapHazard(Guid.Empty, "Pothole", severity, stage, null, 6, 3, default, null));

    private static (string Best, string? Reason, IReadOnlyList<RouteOption> Options) Compare(
        params (double Minutes, TripHazard[] Hazards)[] routes) =>
        CompareWeather(TripMode.Car, [.. routes.Select(route => (route.Minutes, route.Hazards, (TripWeather[]?)null))]);

    private static TripWeather Sky(WeatherCondition condition, DrivingLevel level, bool wholeDay = false) =>
        new(0, null, default, condition, 28, null, null, 0, null, 5, null, null, wholeDay, level);

    private static readonly TripWeather Dry = Sky(WeatherCondition.Clear, DrivingLevel.NoWarning);
    private static readonly TripWeather Storm = Sky(WeatherCondition.Thunderstorm, DrivingLevel.Danger);

    private static (string Best, string? Reason, IReadOnlyList<RouteOption> Options) CompareWeather(
        TripMode mode,
        params (double Minutes, TripHazard[] Hazards, TripWeather[]? Weather)[] routes)
    {
        // Shapes only have to differ here
        var names = new[] { "a", "b", "c" };
        var (options, reason) = RouteRules.Compare(
            mode,
            [.. routes.Select((route, index) => (
                Road(names[index], route.Minutes),
                (IReadOnlyList<TripHazard>)route.Hazards,
                (IReadOnlyList<TripWeather>?)route.Weather))]);
        Assert.Single(options, option => option.Recommended);
        Assert.Single(options, option => option.Fastest);
        Assert.True(options[0].Recommended);
        return (options[0].Shape, reason, options);
    }

    [Fact]
    public void One_route_needs_no_reason() => Assert.Null(Compare((30, [])).Reason);

    [Fact]
    public void A_small_pothole_is_not_worth_a_detour()
    {
        var (best, reason, options) = Compare((30, [On(HazardSeverity.Low)]), (38, []));
        Assert.Equal("a", best);
        Assert.Equal("The fastest. Another route has 1 fewer known hazard, but takes 8 min longer.", reason);
        Assert.True(options[1].FewestHazards);
    }

    [Fact]
    public void Nobody_is_sent_far_around()
    {
        TripHazard[] many = [.. Enumerable.Repeat(On(HazardSeverity.Critical), 9)];
        Assert.Equal("a", Compare((30, many), (41, [])).Best);
        Assert.Equal("b", Compare((30, many), (40, [])).Best);
        // 30% of ten hours would be too much as well
        Assert.Equal("a", Compare((600, many), (661, [])).Best);
        // Not even shown
        Assert.Single(Compare((30, many), (51, [])).Options);
    }

    [Fact]
    public void Verified_hazards_count_for_more_than_reported_ones()
    {
        Assert.Equal("b", Compare((30, [On(HazardSeverity.High)]), (35, [])).Best);
        Assert.Equal("a", Compare((30, [On(HazardSeverity.High, HazardStage.Reported)]), (35, [])).Best);
    }

    [Fact]
    public void Routes_without_reports_are_never_called_safe()
    {
        var (best, reason, options) = Compare((30, []), (33, []));
        Assert.Equal("a", best);
        Assert.Contains("doesn't mean they are safe", reason);
        Assert.DoesNotContain(options, option => option.FewestHazards);
    }

    [Fact]
    public void A_route_around_a_storm_is_recommended_and_explained()
    {
        // The middle point stands for half of the road: 100 * 0.5 * 0.4 = 20 minutes
        var (best, reason, options) = CompareWeather(
            TripMode.Car, (100, [], [Dry, Storm, Dry]), (115, [], [Dry, Dry, Dry]));
        Assert.Equal("b", best);
        Assert.StartsWith("15 min longer than the fastest route, with better weather expected.", reason);
        Assert.Contains("doesn't mean they are safe", reason);
        Assert.Equal(WeatherCondition.Clear, options[0].Weather);
        Assert.Equal(WeatherCondition.Thunderstorm, options[1].Weather);
        Assert.Equal(DrivingLevel.Danger, options[1].WeatherLevel);

        var (stay, why, _) = CompareWeather(
            TripMode.Car, (100, [], [Dry, Storm, Dry]), (125, [], [Dry, Dry, Dry]));
        Assert.Equal("a", stay);
        Assert.Contains("may have better weather", why);
        // Without a roof the storm counts double
        Assert.Equal("b", CompareWeather(
            TripMode.Motorcycle, (100, [], [Dry, Storm, Dry]), (125, [], [Dry, Dry, Dry])).Best);
    }

    [Fact]
    public void Hazards_and_weather_are_weighed_together()
    {
        Assert.Equal(
            "15 min longer than the fastest route, with 1 fewer severe hazard and better weather expected.",
            CompareWeather(
                TripMode.Car,
                (100, [On(HazardSeverity.High)], [Dry, Storm, Dry]),
                (115, [], [Dry, Dry, Dry])).Reason);
        // Better weather, but the reader must also hear about the hazard
        Assert.Equal(
            "5 min longer than the fastest route, with better weather expected. "
            + "The fastest route has 1 fewer severe hazard.",
            CompareWeather(
                TripMode.Car,
                (100, [], [Dry, Storm, Dry]),
                (105, [On(HazardSeverity.High)], [Dry, Dry, Dry])).Reason);
    }

    [Fact]
    public void Missing_weather_never_makes_a_route_look_better()
    {
        var (best, reason, options) = CompareWeather(
            TripMode.Car, (100, [], [Dry, Storm, Dry]), (105, [], null));
        Assert.Equal("a", best);
        Assert.DoesNotContain("weather", reason);
        Assert.All(options, option => Assert.Null(option.Weather));
    }

    [Fact]
    public void A_flood_counts_double_when_heavy_rain_is_expected()
    {
        var flood = On(HazardSeverity.High);
        Assert.Equal("a", Compare((30, [flood]), (39, [])).Best);
        Assert.Equal("b", Compare((30, [flood with { RainExpected = true }]), (39, [])).Best);
    }

    [Fact]
    public async Task The_api_compares_the_weather_on_each_route()
    {
        // About 160 km. The other one goes through the north, where it is dry.
        var south = Encode((6.5, 3.3), (6.5, 4.0), (6.5, 4.7));
        var north = Encode((6.5, 3.3), (7.0, 4.0), (6.5, 4.7));
        _api.Routes.Says(JsonSerializer.Serialize(new
        {
            trip = Trip(south, 150, "South Road"),
            alternates = new[] { new { trip = Trip(north, 160, "North Road") } }
        }));
        _api.Weather.Respond = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                Forecast(_api.Weather.Requests[^1].Contains("latitude=6.5&longitude=4.0") ? 95 : 0),
                Encoding.UTF8,
                "application/json")
        };
        await _api.QueryAsync(async db =>
        {
            db.Hazards.Add(new Hazard
            {
                Id = Guid.CreateVersion7(), CategoryId = 4, Severity = HazardSeverity.Low,
                Status = HazardStatus.Verified, Latitude = 6.5, Longitude = 3.8
            });
            return await db.SaveChangesAsync();
        });
        var client = await _api.SignedIn();

        var trip = await Plan(client);
        Assert.Equal(north, Text(trip, "shape"));
        Assert.Contains("better weather expected", Text(trip, "routeReason"));
        var routes = trip.GetProperty("routes");
        Assert.Equal("Clear", Text(routes[0], "weather"));
        Assert.Equal("Thunderstorm", Text(routes[1], "weather"));
        Assert.Equal("Danger", Text(routes[1], "weatherLevel"));
        // Both ends are shared, so no area is asked for twice
        Assert.Equal(_api.Weather.Requests.Count, _api.Weather.Requests.Distinct().Count());

        var other = await Plan(client, Text(routes[1], "id"));
        Assert.True(Assert.Single(other.GetProperty("hazards").EnumerateArray()).GetProperty("rainExpected").GetBoolean());
        Assert.Contains("Never drive through moving water", other.GetProperty("report").GetRawText());
    }

    /// <summary>The same weather now and for the next day.</summary>
    private string Forecast(int code)
    {
        var now = _api.Clock.GetUtcNow().ToUnixTimeSeconds();
        T[] Hours<T>(T value) => [.. Enumerable.Repeat(value, 24)];
        return JsonSerializer.Serialize(new
        {
            current = new
            {
                time = now, temperature_2m = 29.0, apparent_temperature = 33.0, precipitation = 0.0,
                weather_code = code, wind_speed_10m = 8.0, wind_gusts_10m = 12.0,
                visibility = 20000.0, is_day = 1, relative_humidity_2m = 80, cloud_cover = 10,
                wind_direction_10m = 200, uv_index = 1.0
            },
            hourly = new
            {
                time = Enumerable.Range(1, 24).Select(hour => now + 3600 * hour),
                temperature_2m = Hours(27.5), precipitation_probability = Hours(90),
                weather_code = Hours(code), apparent_temperature = Hours(31.0), precipitation = Hours(1.0),
                wind_speed_10m = Hours(8.0), wind_gusts_10m = Hours(12.0), visibility = Hours(20000.0),
                relative_humidity_2m = Hours(88)
            },
            daily = new
            {
                time = new[] { now - 3600 }, weather_code = new[] { code },
                temperature_2m_max = new[] { 33.0 }, temperature_2m_min = new[] { 26.0 },
                precipitation_sum = new[] { 4.0 }, precipitation_probability_max = new[] { 70 },
                wind_gusts_10m_max = new[] { 30.0 }, sunrise = new[] { now }, sunset = new[] { now }
            }
        });
    }

    private static string? Tip(int hour, double minutes, Func<int, DrivingLevel> levelAfterHours, bool wholeDay = false)
    {
        var leave = new DateTimeOffset(2026, 1, 5, hour, 10, 0, TimeSpan.FromHours(1));
        return TripRules.LeaveTip(minutes, leave, start =>
        {
            var level = levelAfterHours((int)Math.Ceiling((start - leave).TotalHours));
            return [level == DrivingLevel.Danger ? Storm : Sky(WeatherCondition.Rain, level, wholeDay)];
        });
    }

    [Fact]
    public void A_later_start_is_suggested_only_when_it_helps()
    {
        static Func<int, DrivingLevel> StormFor(int hours) =>
            later => later < hours ? DrivingLevel.Danger : DrivingLevel.Care;

        Assert.StartsWith("If you leave around 12:00, you may miss the thunderstorm.", Tip(9, 60, StormFor(3)));
        // No storm now, or no end to it
        Assert.Null(Tip(9, 60, StormFor(0)));
        Assert.Null(Tip(9, 60, StormFor(24)));
        // It would mean driving in the dark
        Assert.Null(Tip(16, 60, StormFor(3)));
        // Already dark, so wait for the morning if that is drier
        Assert.StartsWith("If you leave around 05:00 tomorrow", Tip(20, 60, StormFor(9)));
        // A forecast for the whole day says nothing about one hour
        Assert.Null(Tip(9, 60, StormFor(3), wholeDay: true));
        Assert.Null(TripRules.LeaveTip(60, default, _ => null));
    }

    private static object Ahead(string? shape = null, Guid[]? known = null, string knownWeather = "NoWarning") => new
    {
        from = new { latitude = 6.5, longitude = 3.3 },
        to = new { latitude = 6.5, longitude = 3.5 },
        mode = "Car",
        shape = shape ?? Straight,
        minutes = 40,
        heading = 90,
        known = known ?? [],
        knownWeather
    };

    private static async Task<JsonElement> Look(HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/trips/ahead", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static bool IsNull(JsonElement item, string name) =>
        item.GetProperty(name).ValueKind == JsonValueKind.Null;

    [Fact]
    public async Task A_new_hazard_ahead_brings_an_offer_only_once()
    {
        ServiceSays();
        _api.Weather.Says(Forecast(0));
        var client = await _api.SignedIn();
        var quiet = await Look(client, Ahead());
        Assert.True(IsNull(quiet, "news") && IsNull(quiet, "offer"));

        await AddHazard(6.5);
        // The shared route service was not needed until now
        Assert.Empty(_api.Routes.Requests);
        var ahead = await Look(client, Ahead());

        Assert.Equal("New on your route: critical pothole in 11 km, verified.", Text(ahead, "news"));
        var offer = ahead.GetProperty("offer");
        Assert.Equal("Another route is 6 min longer, with 1 fewer severe hazard.", Text(offer, "reason"));
        Assert.Equal(Around, Text(offer.GetProperty("trip"), "shape"));
        Assert.Equal(1, offer.GetProperty("trip").GetProperty("steps").GetArrayLength());
        Assert.Contains("\"heading\":90", Encoding.UTF8.GetString(Assert.Single(_api.Routes.Bodies)));

        var id = Assert.Single(ahead.GetProperty("hazards").EnumerateArray())
            .GetProperty("hazard").GetProperty("id").GetGuid();
        var again = await Look(client, Ahead(known: [id]));
        Assert.True(IsNull(again, "news") && IsNull(again, "offer"));
        Assert.Equal(1, again.GetProperty("hazards").GetArrayLength());
    }

    [Fact]
    public async Task Small_or_unavoidable_news_brings_no_offer()
    {
        ServiceSays();
        _api.Weather.Says(Forecast(0));
        var client = await _api.SignedIn();
        await AddHazard(6.5, HazardSeverity.Moderate);
        Assert.True(IsNull(await Look(client, Ahead()), "news"));

        // Severe, but the other road is just as bad
        await AddHazard(6.5, HazardSeverity.High, HazardStatus.Submitted);
        await AddHazard(6.55, HazardSeverity.High);
        var ahead = await Look(client, Ahead());
        Assert.EndsWith("high pothole in 11 km, not verified.", Text(ahead, "news"));
        Assert.True(IsNull(ahead, "offer"));

        // Without the route service there is still a warning
        _api.Routes.Respond = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        await AddHazard(6.5);
        var warned = await Look(client, Ahead(Encode((6.5, 3.31), (6.5, 3.4), (6.5, 3.5))));
        Assert.StartsWith("New on your route: 2 severe hazards.", Text(warned, "news"));
    }

    [Fact]
    public async Task A_new_storm_is_news_but_a_known_one_is_not()
    {
        ServiceSays();
        _api.Weather.Says(Forecast(95));
        var client = await _api.SignedIn();
        var ahead = await Look(client, Ahead());
        Assert.Equal("A thunderstorm is now expected where you are.", Text(ahead, "news"));
        Assert.Equal("Danger", Text(ahead, "weatherLevel"));
        // The storm is on both roads
        Assert.True(IsNull(ahead, "offer"));
        Assert.True(IsNull(await Look(client, Ahead(knownWeather: "Danger")), "news"));
    }

    [Fact]
    public async Task Looking_ahead_needs_an_account_and_a_real_line()
    {
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await _api.HttpsClient().PostAsJsonAsync("/api/trips/ahead", Ahead())).StatusCode);
        var client = await _api.SignedIn();
        string[] broken =
        [
            "", "?", "~~~~", "~~~~~~~~~~?", "hello there", Encode((6.5, 3.3)), Straight + "?", Straight + "~",
            Encode((51.5, 0.1), (51.6, 0.1)), new string('?', 100_001)
        ];
        foreach (var shape in broken)
        {
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/api/trips/ahead", Ahead(shape))).StatusCode);
        }
    }

    [Fact]
    public void A_route_that_is_only_faster_is_not_offered()
    {
        (Route, IReadOnlyList<TripHazard>, IReadOnlyList<TripWeather>?) Way(
            string shape, double minutes, params TripHazard[] hazards) => (Road(shape, minutes), hazards, null);
        var critical = On(HazardSeverity.Critical);
        Assert.Null(RouteRules.Offer(TripMode.Car, Way("a", 60), [Way("b", 30)]));
        // Four minutes better is not worth a change
        Assert.Null(RouteRules.Offer(TripMode.Car, Way("a", 60, critical), [Way("b", 71)]));
        Assert.Null(RouteRules.Offer(TripMode.Car, Way("a", 60, critical, critical), [Way("b", 79)]));
        Assert.Null(RouteRules.Offer(TripMode.Car, Way("a", 60, critical), []));
        Assert.Equal(
            "Another route is 3 min faster, with 1 fewer severe hazard.",
            RouteRules.Offer(TripMode.Car, Way("a", 60, critical), [Way("b", 57)])?.Reason);
        Assert.StartsWith(
            "Another route takes about as long,",
            RouteRules.Offer(TripMode.Car, Way("a", 60, critical), [Way("b", 60)])?.Reason);
    }

    [Fact]
    public void Fewer_but_worse_hazards_do_not_get_the_name()
    {
        var (best, _, options) = Compare(
            (30, [On(HazardSeverity.Critical)]),
            (32, [On(HazardSeverity.Low), On(HazardSeverity.Low)]));
        Assert.Equal("b", best);
        Assert.DoesNotContain(options, option => option.FewestHazards);
    }
}
