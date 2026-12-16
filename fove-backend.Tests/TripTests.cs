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

public sealed class TripTests : IDisposable
{
    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    // A straight road to the east, about 22 km, past the hazard that Submit adds
    private static readonly string Shape = Encode((6.5244, 3.3), (6.5244, 3.4), (6.5244, 3.5));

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

    private static string RouteAnswer(double seconds = 3600) => JsonSerializer.Serialize(new
    {
        trip = new
        {
            summary = new { time = seconds, length = 22.1, has_toll = false, has_ferry = false },
            legs = new[]
            {
                new
                {
                    shape = Shape,
                    maneuvers = new object[]
                    {
                        new { instruction = "Drive east.", length = 2.0, street_names = new[] { "Short Street" } },
                        new { type = 15, instruction = "Continue.", time = 1800.0, length = 20.0, street_names = new[] { "Long Road" }, begin_shape_index = 1, end_shape_index = 2 },
                        new { instruction = "You have arrived.", length = 0.1 }
                    }
                }
            }
        }
    });

    private void WeatherSays(int nowCode, int laterCode)
    {
        var now = _api.Clock.GetUtcNow().ToUnixTimeSeconds();
        _api.Weather.Says(JsonSerializer.Serialize(new
        {
            current = new
            {
                time = now, temperature_2m = 29.0, apparent_temperature = 33.0, precipitation = 0.0,
                weather_code = nowCode, wind_speed_10m = 8.0, wind_gusts_10m = 12.0,
                visibility = 20000.0, is_day = 1, relative_humidity_2m = 80, cloud_cover = 10,
                wind_direction_10m = 200, uv_index = 1.0
            },
            hourly = new
            {
                time = new[] { now + 3600 },
                temperature_2m = new[] { 27.5 },
                precipitation_probability = new[] { 90 },
                weather_code = new[] { laterCode },
                apparent_temperature = new[] { 31.0 },
                precipitation = new[] { 6.5 },
                wind_speed_10m = new[] { 20.0 },
                wind_gusts_10m = new[] { 45.0 },
                visibility = new[] { 3000.0 },
                relative_humidity_2m = new[] { 88 }
            },
            daily = new
            {
                time = new[] { now - 3600 }, weather_code = new[] { 61 },
                temperature_2m_max = new[] { 33.0 }, temperature_2m_min = new[] { 26.0 },
                precipitation_sum = new[] { 4.0 }, precipitation_probability_max = new[] { 70 },
                wind_gusts_10m_max = new[] { 30.0 }, sunrise = new[] { now }, sunset = new[] { now }
            }
        }));
    }

    private static object Request(string mode = "Car", double toLatitude = 6.5244) => new
    {
        from = new { latitude = 6.5244, longitude = 3.3 },
        to = new { latitude = toLatitude, longitude = 3.5 },
        mode
    };

    private static async Task<JsonElement> Plan(HttpClient client, string mode = "Car")
    {
        var response = await client.PostAsJsonAsync("/api/trips", Request(mode));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task A_trip_has_time_roads_hazards_and_the_weather_on_arrival()
    {
        _api.Routes.Says(RouteAnswer());
        WeatherSays(nowCode: 0, laterCode: 95);
        var ada = await _api.SignedIn();
        var bola = await _api.SignedIn("bola@example.com");
        await Submit(ada);
        // Two kilometres from the road, so not part of the trip
        await _api.QueryAsync(async db =>
        {
            db.Hazards.Add(new Hazard
            {
                Id = Guid.CreateVersion7(), CategoryId = 1, Latitude = 6.5424, Longitude = 3.4
            });
            return await db.SaveChangesAsync();
        });

        var trip = await Plan(bola);

        Assert.Equal(60, trip.GetProperty("minutes").GetDouble());
        Assert.Equal("Long Road", trip.GetProperty("roads")[0].GetProperty("name").GetString());
        Assert.Equal(3.4, trip.GetProperty("roads")[0].GetProperty("longitude").GetDouble());
        Assert.Equal(3, trip.GetProperty("steps").GetArrayLength());
        var turn = trip.GetProperty("steps")[1];
        Assert.Equal("Left", turn.GetProperty("turn").GetString());
        Assert.Equal(30, turn.GetProperty("minutes").GetDouble());
        Assert.Equal(1, turn.GetProperty("shapeIndex").GetInt32());

        var hazard = Assert.Single(trip.GetProperty("hazards").EnumerateArray());
        Assert.InRange(hazard.GetProperty("atKm").GetDouble(), 8.6, 8.9);
        Assert.Equal(
            JsonValueKind.Null,
            hazard.GetProperty("hazard").GetProperty("ownReportId").ValueKind);

        var weather = trip.GetProperty("weather");
        Assert.Equal(2, weather.GetArrayLength());
        Assert.Equal("Clear", weather[0].GetProperty("condition").GetString());
        Assert.Equal("Thunderstorm", weather[1].GetProperty("condition").GetString());
        Assert.Equal(6.5, weather[1].GetProperty("rainMm").GetDouble());
        Assert.Equal(88, weather[1].GetProperty("humidity").GetInt32());
        Assert.Equal("Danger", weather[1].GetProperty("level").GetString());
        Assert.Equal("Danger", trip.GetProperty("report").GetProperty("level").GetString());
        Assert.Contains("gusts of 45 km/h", trip.GetProperty("report").GetRawText());
    }

    [Fact]
    public async Task Rejected_hazards_are_left_out_and_a_missing_forecast_is_admitted()
    {
        _api.Routes.Says(RouteAnswer());
        var client = await _api.SignedIn();
        await Submit(client);
        await _api.QueryAsync(db => db.Hazards.ExecuteUpdateAsync(
            set => set.SetProperty(h => h.Status, HazardStatus.Rejected)));

        var trip = await Plan(client);

        Assert.Equal(0, trip.GetProperty("hazards").GetArrayLength());
        Assert.Equal(0, trip.GetProperty("weather").GetArrayLength());
        Assert.True(trip.GetProperty("weatherIncomplete").GetBoolean());
    }

    [Fact]
    public async Task Hours_too_far_ahead_use_the_forecast_for_that_day()
    {
        _api.Routes.Says(RouteAnswer(seconds: 5 * 3600));
        WeatherSays(nowCode: 0, laterCode: 0);

        var weather = (await Plan(await _api.SignedIn())).GetProperty("weather");

        Assert.True(weather[1].GetProperty("wholeDay").GetBoolean());
        Assert.Equal("Rain", weather[1].GetProperty("condition").GetString());
    }

    [Fact]
    public async Task A_bus_shares_the_car_route_without_asking_again()
    {
        _api.Routes.Says(RouteAnswer());
        var client = await _api.SignedIn();

        await Plan(client);
        var bus = await Plan(client, "Bus");

        Assert.Equal("Bus", bus.GetProperty("mode").GetString());
        Assert.Single(_api.Routes.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error_code":154}""", HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest, """{"error_code":100}""", HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, "", HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.OK, "{}", HttpStatusCode.ServiceUnavailable)]
    public async Task Missing_routes_and_a_broken_service_are_told_apart(
        HttpStatusCode status,
        string answer,
        HttpStatusCode expected)
    {
        _api.Routes.Respond = () => new HttpResponseMessage(status)
        {
            Content = new StringContent(answer, Encoding.UTF8, "application/json")
        };
        var response = await (await _api.SignedIn()).PostAsJsonAsync("/api/trips", Request());
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Only_valid_trips_from_signed_in_users_are_planned()
    {
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await _api.HttpsClient().PostAsJsonAsync("/api/trips", Request())).StatusCode);

        var client = await _api.SignedIn();
        var here = new { latitude = 6.5, longitude = 3.3 };
        object[] invalid =
        [
            Request(toLatitude: 51),
            Request(mode: "Rocket"),
            new { from = here, to = here, mode = "Car" },
            new { from = here, mode = "Car" },
            new { from = here, to = new { latitude = 7.0 }, mode = "Car" }
        ];
        foreach (var request in invalid)
        {
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/api/trips", request)).StatusCode);
        }

        Assert.Empty(_api.Routes.Requests);
    }

    private static readonly DateTimeOffset Morning = new(2026, 1, 5, 8, 0, 0, TimeSpan.FromHours(1));

    private static Route Road(double minutes) => new(minutes, 10, false, false, Shape, [], []);

    private static TripHazard At(double km, HazardSeverity severity, HazardStage stage) =>
        new(km, new MapHazard(Guid.Empty, "Pothole", severity, stage, null, 6, 3, Morning, null));

    [Fact]
    public void A_short_dry_trip_by_day_has_no_findings()
    {
        var report = TripRules.For(TripMode.Car, Road(30), Morning, [], []);
        Assert.Equal(DrivingLevel.NoWarning, report.Level);
        Assert.Empty(report.Findings);
    }

    [Theory]
    [InlineData(HazardStage.Verified, DrivingLevel.Danger)]
    [InlineData(HazardStage.Reported, DrivingLevel.Care)]
    public void An_unverified_severe_hazard_is_not_presented_as_certain_danger(
        HazardStage stage,
        DrivingLevel level)
    {
        var report = TripRules.For(
            TripMode.Car,
            Road(30),
            Morning,
            [At(2, HazardSeverity.Low, stage), At(3.44, HazardSeverity.Critical, stage)],
            []);
        Assert.Equal(level, report.Level);
        Assert.Contains("3.4 km", report.Findings[0].Text);
        Assert.Equal(2, report.Findings.Count);
    }

    [Theory]
    [InlineData(8, 30, 0)]
    [InlineData(18, 70, 1)]
    [InlineData(4, 30, 1)]
    public void Trips_in_the_dark_are_mentioned(int hour, double minutes, int findings)
    {
        var leave = new DateTimeOffset(2026, 1, 5, hour, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(findings, TripRules.For(TripMode.Car, Road(minutes), leave, [], []).Findings.Count);
    }
}
