using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class HazardMapTests : IDisposable
{
    private const string Lagos = "south=6&west=3&north=7&east=4";

    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private static Task<JsonElement> Map(HttpClient client, string query = Lagos) =>
        client.GetFromJsonAsync<JsonElement>($"/api/hazards?{query}");

    private static int Count(JsonElement map) => map.GetProperty("hazards").GetArrayLength();

    private Task SetStatus(HazardStatus status) => _api.QueryAsync(db =>
        db.Hazards.ExecuteUpdateAsync(set => set.SetProperty(h => h.Status, status)));

    [Fact]
    public async Task Everyone_signed_in_sees_basic_facts_but_nothing_private()
    {
        var ada = await _api.SignedIn();
        var bola = await _api.SignedIn("bola@example.com");
        var reportId = (await Submit(ada, "Private title")).GetProperty("id").GetString();

        var forBola = Assert.Single((await Map(bola)).GetProperty("hazards").EnumerateArray());
        Assert.Equal("Pothole", forBola.GetProperty("category").GetString());
        Assert.Equal("High", forBola.GetProperty("severity").GetString());
        Assert.Equal("Reported", forBola.GetProperty("stage").GetString());
        Assert.Equal(JsonValueKind.Null, forBola.GetProperty("ownReportId").ValueKind);

        // The exact list of fields, so that adding a private one fails this test
        Assert.Equal(
            ["id", "category", "severity", "stage", "roadName", "latitude", "longitude", "reportedAt", "ownReportId",
                "reportCount", "stillThere", "gone", "mayBeFixed", "myAnswer"],
            forBola.EnumerateObject().Select(property => property.Name));

        var forAda = Assert.Single((await Map(ada)).GetProperty("hazards").EnumerateArray());
        Assert.Equal(reportId, forAda.GetProperty("ownReportId").GetString());
    }

    [Fact]
    public async Task The_map_needs_a_signed_in_user()
    {
        var response = await _api.HttpsClient().GetAsync($"/api/hazards?{Lagos}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Only_hazards_inside_the_area_and_filters_are_returned()
    {
        var client = await _api.SignedIn();
        await Submit(client);

        Assert.Equal(1, Count(await Map(client)));
        Assert.Equal(0, Count(await Map(client, "south=8&west=3&north=9&east=4")));
        Assert.Equal(1, Count(await Map(client, $"{Lagos}&categoryId=1&severity=High")));
        Assert.Equal(0, Count(await Map(client, $"{Lagos}&categoryId=2")));
        Assert.Equal(0, Count(await Map(client, $"{Lagos}&severity=Low")));
    }

    [Theory]
    [InlineData(HazardStatus.Submitted, "Reported", true)]
    [InlineData(HazardStatus.FurtherInspection, "Reported", true)]
    [InlineData(HazardStatus.Verified, "Verified", true)]
    [InlineData(HazardStatus.InProgress, "Verified", true)]
    [InlineData(HazardStatus.Resolved, "Resolved", false)]
    public async Task Each_status_belongs_to_one_stage(
        HazardStatus status,
        string stage,
        bool shownByDefault)
    {
        var client = await _api.SignedIn();
        await Submit(client);
        await SetStatus(status);

        Assert.Equal(shownByDefault ? 1 : 0, Count(await Map(client)));
        foreach (var option in new[] { "Reported", "Verified", "Resolved" })
        {
            Assert.Equal(
                option == stage ? 1 : 0,
                Count(await Map(client, $"{Lagos}&stage={option}")));
        }
    }

    [Fact]
    public async Task Rejected_reports_are_never_on_the_map()
    {
        var client = await _api.SignedIn();
        await Submit(client);
        await SetStatus(HazardStatus.Rejected);

        foreach (var option in new[] { "", "&stage=Reported", "&stage=Verified", "&stage=Resolved" })
        {
            Assert.Equal(0, Count(await Map(client, Lagos + option)));
        }
    }

    [Fact]
    public async Task A_crowded_area_is_cut_off_and_says_so()
    {
        var client = await _api.SignedIn();
        await _api.QueryAsync(async db =>
        {
            db.Hazards.AddRange(Enumerable.Range(0, 501).Select(_ => new Hazard
            {
                Id = Guid.CreateVersion7(),
                CategoryId = 1,
                Latitude = 6.5,
                Longitude = 3.4
            }));
            return await db.SaveChangesAsync();
        });

        var map = await Map(client);
        Assert.Equal(500, Count(map));
        Assert.True(map.GetProperty("truncated").GetBoolean());
    }

    [Theory]
    [InlineData("south=6&west=3&north=7")]
    [InlineData("south=7&west=3&north=6&east=4")]
    [InlineData("south=-91&west=3&north=7&east=4")]
    [InlineData("south=6&west=3&north=7&east=4&stage=Rejected")]
    public async Task An_invalid_area_is_rejected(string query)
    {
        var client = await _api.SignedIn();
        var response = await client.GetAsync($"/api/hazards?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
