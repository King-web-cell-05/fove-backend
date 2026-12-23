using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class SavedTests : IDisposable
{
    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private static object Place(string label = "Home", double latitude = 6.6) =>
        new { label, placeName = "Allen Avenue, Ikeja", latitude, longitude = 3.35 };

    private static async Task<JsonElement> List(HttpClient client, string what) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/saved/{what}");

    [Fact]
    public async Task Places_are_private_and_a_label_is_used_once()
    {
        var ada = await _api.SignedIn();
        var bola = await _api.SignedIn("bola@example.com");
        await ada.PostAsJsonAsync("/api/saved/places", Place());
        var changed = await ada.PostAsJsonAsync("/api/saved/places", Place(" Home ", 6.7));

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var home = Assert.Single((await List(ada, "places")).EnumerateArray());
        Assert.Equal(6.7, home.GetProperty("latitude").GetDouble());
        Assert.Empty((await List(bola, "places")).EnumerateArray());

        var address = $"/api/saved/places/{home.GetProperty("id").GetString()}";
        Assert.Equal(HttpStatusCode.NotFound, (await bola.DeleteAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ada.DeleteAsync(address)).StatusCode);
        Assert.Empty((await List(ada, "places")).EnumerateArray());
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await _api.HttpsClient().GetAsync("/api/saved/places")).StatusCode);
    }

    [Fact]
    public async Task Places_are_checked_and_limited()
    {
        var ada = await _api.SignedIn();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await ada.PostAsJsonAsync("/api/saved/places", Place(latitude: 51.5))).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await ada.PostAsJsonAsync("/api/saved/places", Place(" "))).StatusCode);

        for (var number = 0; number < SavedService.MaxPlaces; number++)
        {
            await ada.PostAsJsonAsync("/api/saved/places", Place($"Place {number}"));
        }

        Assert.Equal(
            HttpStatusCode.Conflict,
            (await ada.PostAsJsonAsync("/api/saved/places", Place("One more"))).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await ada.PostAsJsonAsync("/api/saved/places", Place("Place 1"))).StatusCode);
    }

    [Fact]
    public async Task Trips_are_private_and_alerts_can_change()
    {
        _api.Routes.Says(EastRoad());
        var ada = await _api.SignedIn();
        var bola = await _api.SignedIn("bola@example.com");
        Assert.Equal(
            HttpStatusCode.OK,
            (await ada.PostAsJsonAsync("/api/saved/trips", Trip())).StatusCode);

        var trip = Assert.Single((await List(ada, "trips")).EnumerateArray());
        Assert.Equal("Work", trip.GetProperty("from").GetProperty("name").GetString());
        Assert.True(trip.GetProperty("alerts").GetBoolean());
        Assert.False(trip.TryGetProperty("shape", out _));
        Assert.Empty((await List(bola, "trips")).EnumerateArray());

        var address = $"/api/saved/trips/{trip.GetProperty("id").GetString()}";
        var off = new { alerts = false };
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await bola.PostAsJsonAsync($"{address}/alerts", off)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await ada.PostAsJsonAsync($"{address}/alerts", off)).StatusCode);
        Assert.False(Assert.Single((await List(ada, "trips")).EnumerateArray())
            .GetProperty("alerts").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await bola.DeleteAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ada.DeleteAsync(address)).StatusCode);
    }

    [Fact]
    public async Task A_trip_without_a_route_is_not_saved()
    {
        var ada = await _api.SignedIn();
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await ada.PostAsJsonAsync("/api/saved/trips", Trip())).StatusCode);
        Assert.Empty((await List(ada, "trips")).EnumerateArray());
    }

    [Fact]
    public async Task Deleting_the_account_removes_places_trips_and_devices()
    {
        _api.Routes.Says(EastRoad());
        var ada = await _api.SignedIn();
        await ada.PostAsJsonAsync("/api/saved/places", Place());
        await ada.PostAsJsonAsync("/api/saved/trips", Trip());
        using var phone = new TestPhone();
        await phone.SwitchOn(ada);

        await ada.PostAsJsonAsync("/api/auth/delete-account", new { password = "Str0ng!pass" });

        Assert.Equal(0, await _api.QueryAsync(async db =>
            await db.SavedPlaces.CountAsync()
            + await db.SavedTrips.CountAsync()
            + await db.PushDevices.CountAsync()));
    }

    [Fact]
    public async Task A_report_sent_twice_from_a_phone_is_saved_once()
    {
        var ada = await _api.SignedIn();
        var report = Valid();
        report["clientId"] = Guid.NewGuid();
        report["seenAt"] = _api.Clock.GetUtcNow().AddHours(-5);

        var first = await ada.PostAsJsonAsync("/api/reports", report);
        var second = await ada.PostAsJsonAsync("/api/reports", report);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(
            (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString(),
            (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString());
        Assert.Equal(1, await _api.QueryAsync(db => db.Hazards.CountAsync()));
        Assert.NotNull(await _api.QueryAsync(db =>
            db.HazardReports.Select(saved => saved.SeenAt).SingleAsync()));

        // Somebody else with the same value is somebody else
        var bola = await _api.SignedIn("bola@example.com");
        await bola.PostAsJsonAsync("/api/reports", report);
        Assert.Equal(2, await _api.QueryAsync(db => db.HazardReports.CountAsync()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-24 * 30)]
    public async Task An_impossible_time_is_ignored(int hours)
    {
        var report = Valid();
        report["seenAt"] = _api.Clock.GetUtcNow().AddHours(hours);
        await (await _api.SignedIn()).PostAsJsonAsync("/api/reports", report);
        Assert.Null(await _api.QueryAsync(db =>
            db.HazardReports.Select(saved => saved.SeenAt).SingleAsync()));
    }
}
