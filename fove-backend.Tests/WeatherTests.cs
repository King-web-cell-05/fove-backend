using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace fove_backend.Tests;

public sealed class WeatherTests : IDisposable
{
    private const string Answer = """
        {
          "current": { "time": 1000, "temperature_2m": 29.1, "apparent_temperature": 35.2,
            "precipitation": 1.5, "weather_code": 95, "wind_speed_10m": 8.7,
            "wind_gusts_10m": 20.5, "visibility": 4200.0, "is_day": 0,
            "relative_humidity_2m": 85, "cloud_cover": 40, "wind_direction_10m": 222, "uv_index": 0.5 },
          "hourly": { "time": [0, 3600, 7200], "temperature_2m": [30.0, 28.8, 28.7],
            "precipitation_probability": [10, 80, null], "weather_code": [0, 65, 45],
            "apparent_temperature": [34.0, 33.0, 32.0], "precipitation": [0, 8.5, 0.1],
            "wind_speed_10m": [5, 6, 7], "wind_gusts_10m": [10, 45, 12],
            "visibility": [20000.0, 3000.0, null], "relative_humidity_2m": [80, 90, 95] },
          "daily": { "time": [0], "weather_code": [61], "temperature_2m_max": [33.0],
            "temperature_2m_min": [26.2], "precipitation_sum": [4.5],
            "precipitation_probability_max": [73], "wind_gusts_10m_max": [31.0],
            "sunrise": [20000], "sunset": [64000] }
        }
        """;

    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private void ServerSays(string json) => _api.Weather.Respond = () =>
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static Task<HttpResponseMessage> Get(
        HttpClient client,
        string location = "latitude=6.5244&longitude=3.3792") =>
        client.GetAsync($"/api/weather?{location}");

    [Fact]
    public async Task Weather_is_translated_and_past_hours_are_left_out()
    {
        ServerSays(Answer);

        var response = await Get(await _api.SignedIn());
        var weather = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("Thunderstorm", weather.GetProperty("condition").GetString());
        Assert.False(weather.GetProperty("isDay").GetBoolean());
        Assert.Equal(29.1, weather.GetProperty("temperatureC").GetDouble());
        Assert.Equal(4.2, weather.GetProperty("visibilityKm").GetDouble());

        var hours = weather.GetProperty("hours");
        Assert.Equal(2, hours.GetArrayLength());
        Assert.Equal("HeavyRain", hours[0].GetProperty("condition").GetString());
        Assert.Equal(80, hours[0].GetProperty("rainChance").GetInt32());
        Assert.Equal(8.5, hours[0].GetProperty("rainMm").GetDouble());
        Assert.Equal(3.0, hours[0].GetProperty("visibilityKm").GetDouble());
        Assert.Equal(JsonValueKind.Null, hours[1].GetProperty("rainChance").ValueKind);

        var day = Assert.Single(weather.GetProperty("days").EnumerateArray());
        Assert.Equal("Rain", day.GetProperty("condition").GetString());
        Assert.Equal(33.0, day.GetProperty("highC").GetDouble());
        Assert.Equal("Danger", weather.GetProperty("driving").GetProperty("level").GetString());
    }

    [Fact]
    public async Task Only_a_rounded_location_is_sent_and_nearby_requests_share_it()
    {
        ServerSays(Answer);
        var client = await _api.SignedIn();

        await Get(client);
        await Get(client, "latitude=6.5301&longitude=3.4011");

        var request = Assert.Single(_api.Weather.Requests);
        Assert.Contains("latitude=6.5&longitude=3.4&", request);
        Assert.DoesNotContain("6.52", request);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData(null)]
    public async Task A_broken_weather_service_gives_503_and_is_not_remembered(string? answer)
    {
        if (answer is not null)
        {
            ServerSays(answer);
        }

        var client = await _api.SignedIn();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Get(client)).StatusCode);

        ServerSays(Answer);
        Assert.Equal(HttpStatusCode.OK, (await Get(client)).StatusCode);
    }

    [Fact]
    public async Task A_slow_weather_service_gives_503()
    {
        _api.Weather.Respond = () => throw new TaskCanceledException();
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await Get(await _api.SignedIn())).StatusCode);
    }

    [Fact]
    public async Task Weather_needs_a_signed_in_user_and_a_place_in_Nigeria()
    {
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Get(_api.HttpsClient())).StatusCode);

        var client = await _api.SignedIn();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Get(client, "latitude=51.5&longitude=-0.1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(client, "latitude=6.5")).StatusCode);
        Assert.Empty(_api.Weather.Requests);
    }
}
