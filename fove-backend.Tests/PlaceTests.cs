using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.DTOs.Weather;
using fove_backend.Models;
using fove_backend.Services.Weather;
using Microsoft.EntityFrameworkCore;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class PlaceTests : IDisposable
{
    private const string Here = "latitude=6.52441&longitude=3.37921";

    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private static object Place(object properties) =>
        new { properties, geometry = new { coordinates = new[] { 3.35, 6.61 } } };

    private static string Features(params object[] features) =>
        JsonSerializer.Serialize(new { features });

    [Fact]
    public async Task Search_returns_distinct_places_in_Nigeria_and_is_cached()
    {
        var mall = Place(new { name = "City Mall", city = "Ikeja", state = "Lagos", countrycode = "NG" });
        _api.Places.Says(Features(
            mall,
            mall,
            Place(new { name = "Elsewhere", countrycode = "BJ" }),
            Place(new { countrycode = "NG" })));
        var client = await _api.SignedIn();

        var places = await client.GetFromJsonAsync<JsonElement>("/api/places/search?q=City%26x");
        await client.GetAsync("/api/places/search?q=city%26X");

        var place = Assert.Single(places.EnumerateArray());
        Assert.Equal("City Mall", place.GetProperty("name").GetString());
        Assert.Equal("Ikeja, Lagos", place.GetProperty("detail").GetString());
        Assert.Equal(6.61, place.GetProperty("latitude").GetDouble());
        Assert.Contains("q=city%26x&limit", Assert.Single(_api.Places.Requests));
    }

    [Theory]
    [InlineData("10 allen avenue", "10 Allen Avenue: Ikeja|Pep: 10 Allen Avenue, Ikeja|Allen Avenue: Ikeja|Shop: 15 Aiyepe Ave, Ikeja")]
    [InlineData("allen avenue", "Pep: 10 Allen Avenue, Ikeja|Allen Avenue: Ikeja|Shop: 15 Aiyepe Ave, Ikeja")]
    public async Task Houses_are_found_by_their_number(string search, string expected)
    {
        _api.Places.Says(Features(
            Place(new { housenumber = "10", street = "Allen Avenue", city = "Ikeja", countrycode = "NG" }),
            Place(new { name = "Pep", housenumber = "10", street = "Allen Avenue", city = "Ikeja", countrycode = "NG" }),
            Place(new { name = "Allen Avenue", city = "Ikeja", countrycode = "NG" }),
            Place(new { name = "Shop", housenumber = "15", street = "15 Aiyepe Ave", city = "Ikeja", countrycode = "NG" }),
            Place(new { housenumber = "7", countrycode = "NG" })));

        var places = await (await _api.SignedIn()).GetFromJsonAsync<JsonElement>(
            $"/api/places/search?q={Uri.EscapeDataString(search)}");

        Assert.Equal(
            expected.Split('|'),
            places.EnumerateArray().Select(place =>
                $"{place.GetProperty("name").GetString()}: {place.GetProperty("detail").GetString()}"));
    }

    [Fact]
    public async Task A_spot_is_named_after_its_road_rather_than_the_nearest_shop()
    {
        _api.Places.Says(Features(Place(new
        {
            name = "Some Shop",
            osm_key = "shop",
            street = "Allen Avenue",
            city = "Ikeja",
            state = "Lagos"
        })));

        var name = await (await _api.SignedIn())
            .GetFromJsonAsync<JsonElement>($"/api/places/name?{Here}");

        Assert.Equal("Allen Avenue", name.GetProperty("name").GetString());
        Assert.Equal("Ikeja, Lagos", name.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Photos_come_with_credit_and_leave_out_maps_and_unlicensed_files()
    {
        static object Article(int index, string pageimage) => new
        {
            title = $"Place {index}",
            index,
            pageimage,
            coordinates = new[] { new { lat = 6.5, lon = 3.4 } }
        };
        static object File(string name, string license, string host = "upload.wikimedia.org") => new
        {
            title = $"File:{name}",
            imageinfo = new[]
            {
                new
                {
                    thumburl = $"https://{host}/x.jpg",
                    descriptionurl = "https://commons.wikimedia.org/wiki/x",
                    extmetadata = new
                    {
                        Artist = new { value = "<a href=\"//x\">Tunde &amp; Co</a>" },
                        LicenseShortName = new { value = license },
                        LicenseUrl = new { value = "javascript:alert(1)" }
                    }
                }
            }
        };
        static string Pages(params object[] pages) =>
            JsonSerializer.Serialize(new { query = new { pages } });

        _api.Photos.Says(
            Pages(
                Article(2, "No_licence.jpg"),
                Article(1, "Cocoa_House.JPG"),
                Article(3, "Lagos_map_1962.jpg"),
                Article(4, "Elsewhere.jpg")),
            Pages(
                File("Cocoa House.JPG", "CC BY-SA 4.0"),
                File("No licence.jpg", ""),
                File("Elsewhere.jpg", "CC0", "evil.example")));

        var photos = await (await _api.SignedIn())
            .GetFromJsonAsync<JsonElement>($"/api/places/photos?{Here}");

        var photo = Assert.Single(photos.EnumerateArray());
        Assert.Equal("Place 1", photo.GetProperty("title").GetString());
        Assert.Equal("Tunde & Co", photo.GetProperty("author").GetString());
        Assert.Equal(JsonValueKind.Null, photo.GetProperty("licenseUrl").ValueKind);
        Assert.Contains("6.52%7C3.38", _api.Photos.Requests[0]);
        Assert.DoesNotContain("map", _api.Photos.Requests[1]);
    }

    [Fact]
    public async Task Named_photos_must_be_near_and_a_busy_search_is_tried_again()
    {
        static object File(int index, string name, double? lat = null) => new
        {
            title = $"File:{name}",
            index,
            coordinates = lat is null ? null : new[] { new { lat, lon = 3.4 } },
            imageinfo = new[]
            {
                new
                {
                    thumburl = "https://upload.wikimedia.org/x.jpg",
                    descriptionurl = "https://commons.wikimedia.org/wiki/x",
                    extmetadata = new { LicenseShortName = new { value = "CC0" } }
                }
            }
        };
        _api.NamedPhotos.Says(
            """{"error":{"info":"Search is currently too busy."}}""",
            JsonSerializer.Serialize(new
            {
                query = new
                {
                    pages = new[]
                    {
                        File(3, "Allen Avenue 02.jpg"),
                        File(1, "Allen Avenue 01.jpg"),
                        File(2, "Allen Avenue in Kano.jpg", 12.0),
                        File(4, "Allen Avenue market.jpg", 6.6),
                        File(5, "Allen Avenue map.jpg"),
                        File(0, "Allen Avenue cinema Section 016.jpg")
                    }
                }
            }));
        var client = await _api.SignedIn();

        var photos = await client.GetFromJsonAsync<JsonElement>(
            $"/api/places/photos/named?name=Allen%20%22Avenue&{Here}");

        Assert.Equal(
            ["Allen Avenue 01", "Allen Avenue market"],
            photos.EnumerateArray().Select(photo => photo.GetProperty("title").GetString()));
        Assert.Equal(2, _api.NamedPhotos.Requests.Count);
        Assert.Contains("intitle%3A%22Allen%20Avenue%22", _api.NamedPhotos.Requests[1]);

        // Road numbers are never written on photos, so they are not looked up
        await client.GetAsync($"/api/places/photos/named?name=A122&{Here}");
        Assert.Equal(2, _api.NamedPhotos.Requests.Count);
    }

    [Fact]
    public async Task A_place_without_articles_has_no_photos()
    {
        _api.Photos.Says("""{"batchcomplete":true}""");
        var photos = await (await _api.SignedIn())
            .GetFromJsonAsync<JsonElement>($"/api/places/photos?{Here}");
        Assert.Equal(0, photos.GetArrayLength());
    }

    [Theory]
    [InlineData("search?q=lagos")]
    [InlineData("name?" + Here)]
    [InlineData("photos?" + Here)]
    [InlineData("photos/named?name=Allen%20Avenue&" + Here)]
    public async Task Signed_out_users_get_401_and_broken_services_give_503(string path)
    {
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await _api.HttpsClient().GetAsync($"/api/places/{path}")).StatusCode);

        var client = await _api.SignedIn();
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await client.GetAsync($"/api/places/{path}")).StatusCode);

        _api.Places.Says("nonsense");
        _api.Photos.Says("nonsense");
        _api.NamedPhotos.Says("nonsense");
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await client.GetAsync($"/api/places/{path}")).StatusCode);
    }

    [Theory]
    [InlineData("search?q=a")]
    [InlineData("search")]
    [InlineData("name?latitude=51&longitude=0")]
    [InlineData("photos?latitude=6")]
    [InlineData("photos/named?" + Here)]
    public async Task Invalid_questions_are_rejected(string path)
    {
        var client = await _api.SignedIn();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.GetAsync($"/api/places/{path}")).StatusCode);
    }

    [Fact]
    public async Task Report_counts_cover_only_your_own_reports()
    {
        var ada = await _api.SignedIn();
        var bola = await _api.SignedIn("bola@example.com");
        await Submit(ada, "First report");
        await _api.QueryAsync(db => db.Hazards.ExecuteUpdateAsync(
            set => set.SetProperty(h => h.Status, HazardStatus.InProgress)));
        await Submit(ada, "Second report");
        await Submit(bola, "Not from Ada");

        var counts = await ada.GetFromJsonAsync<JsonElement>("/api/reports/counts");
        Assert.Equal(2, counts.GetProperty("total").GetInt32());
        Assert.Equal(1, counts.GetProperty("waiting").GetInt32());
        Assert.Equal(1, counts.GetProperty("verified").GetInt32());
        Assert.Equal(0, counts.GetProperty("resolved").GetInt32());
    }

    [Theory]
    [InlineData(WeatherCondition.Clear, 10.0, 10, WeatherCondition.Clear, DrivingLevel.NoWarning, 0)]
    [InlineData(WeatherCondition.Clear, 10.0, 10, WeatherCondition.HeavyRain, DrivingLevel.Care, 1)]
    [InlineData(WeatherCondition.Drizzle, 10.0, 45, WeatherCondition.Clear, DrivingLevel.Care, 2)]
    [InlineData(WeatherCondition.Fog, 0.5, 10, WeatherCondition.Clear, DrivingLevel.Danger, 1)]
    [InlineData(WeatherCondition.HeavyRain, null, 65, WeatherCondition.HeavyRain, DrivingLevel.Danger, 2)]
    public void Driving_rules(
        WeatherCondition now,
        double? visibility,
        double gusts,
        WeatherCondition next,
        DrivingLevel level,
        int reasons)
    {
        var advice = DrivingRules.For(
            now,
            visibility,
            gusts,
            [new HourForecast(DateTimeOffset.UnixEpoch, next, 28, 30, 50, 0, 5, 10, 20, 80)]);
        Assert.Equal(level, advice.Level);
        Assert.Equal(reasons, advice.Reasons.Count);
    }
}
