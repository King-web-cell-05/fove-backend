using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Trips;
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
        params (double Minutes, TripHazard[] Hazards)[] routes)
    {
        // Shapes only have to differ here
        var names = new[] { "a", "b", "c" };
        var (options, reason) = RouteRules.Compare(
            TripMode.Car,
            [.. routes.Select((route, index) =>
                (Road(names[index], route.Minutes), (IReadOnlyList<TripHazard>)route.Hazards))]);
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
    public void Fewer_but_worse_hazards_do_not_get_the_name()
    {
        var (best, _, options) = Compare(
            (30, [On(HazardSeverity.Critical)]),
            (32, [On(HazardSeverity.Low), On(HazardSeverity.Low)]));
        Assert.Equal("b", best);
        Assert.DoesNotContain(options, option => option.FewestHazards);
    }
}
