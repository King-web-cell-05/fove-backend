using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class TrustAndInsightTests : IDisposable
{
    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private static async Task Report(HttpClient client, string title, string road = "Ikorodu Road")
    {
        var report = Valid(title);
        report["roadName"] = road;
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/reports", report)).StatusCode);
    }

    private Task<Guid> Find(string title) => _api.QueryAsync(db => db.HazardReports
        .Where(report => report.Title == title)
        .Select(report => report.HazardId)
        .SingleAsync());

    private async Task Decide(HttpClient admin, string title, params string[] steps)
    {
        var from = "Submitted";
        foreach (var to in steps)
        {
            _api.Clock.Advance(TimeSpan.FromMinutes(1));
            await Review(admin, await Find(title), from, to);
            from = to;
        }
    }

    [Theory]
    [InlineData(0, 0, TrustLevel.New)]
    [InlineData(2, 0, TrustLevel.New)]
    [InlineData(3, 0, TrustLevel.Trusted)]
    [InlineData(4, 1, TrustLevel.Trusted)]
    [InlineData(3, 1, TrustLevel.Mixed)]
    [InlineData(1, 2, TrustLevel.Low)]
    public void Levels(int accepted, int rejected, TrustLevel level) =>
        Assert.Equal(level, ReporterTrustService.LevelOf(accepted, rejected));

    [Fact]
    public async Task Trusted_people_come_first_but_nothing_is_verified_by_itself()
    {
        var ada = await _api.SignedIn();
        var bola = await _api.SignedIn("bola@example.com");
        var admin = await _api.SignedInAdmin();
        foreach (var title in new[] { "First one", "Second one", "Third one" })
        {
            await Report(ada, title);
            await Decide(admin, title, "Verified");
        }

        await Report(bola, "Older report");
        _api.Clock.Advance(TimeSpan.FromMinutes(1));
        await Report(ada, "Newer report");

        var queue = (await admin.GetFromJsonAsync<JsonElement>("/api/admin/hazards"))
            .GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["Newer report", "Older report"], queue.Select(item => item.GetProperty("title").GetString()));
        Assert.Equal([true, false], queue.Select(item => item.GetProperty("fromTrusted").GetBoolean()));
        Assert.All(queue, item => Assert.Equal("Submitted", item.GetProperty("status").GetString()));

        var details = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/hazards/{await Find("Newer report")}");
        var trust = details.GetProperty("reports")[0].GetProperty("trust");
        Assert.Equal("Trusted", trust.GetProperty("level").GetString());
        Assert.Equal(3, trust.GetProperty("accepted").GetInt32());

        // Nobody else learns about it
        Assert.DoesNotContain("trust", await ada.GetStringAsync("/api/reports"));
        Assert.DoesNotContain("trust", (await ada.GetStringAsync(
            "/api/hazards?south=6&north=7&west=3&east=4")).ToLowerInvariant());
    }

    [Fact]
    public async Task Joining_a_verified_hazard_earns_nothing()
    {
        await Report(await _api.SignedIn(), "Real find");
        await Decide(await _api.SignedInAdmin(), "Real find", "Verified");
        _api.Clock.Advance(TimeSpan.FromMinutes(1));
        var bola = await _api.SignedIn("bola@example.com");
        var joined = Valid("Me too please");
        joined["hazardId"] = await Find("Real find");
        Assert.Equal(HttpStatusCode.Created, (await bola.PostAsJsonAsync("/api/reports", joined)).StatusCode);

        using var scope = _api.Services.CreateScope();
        var ids = await _api.QueryAsync(db => db.Users.Select(user => user.Id).ToListAsync());
        var trust = await scope.ServiceProvider.GetRequiredService<ReporterTrustService>()
            .FindAsync(ids, CancellationToken.None);
        Assert.Equal([0, 1], trust.Values.Select(value => value.Accepted).Order());
    }

    [Fact]
    public async Task Insights_keep_checked_and_unchecked_hazards_apart()
    {
        var ada = await _api.SignedIn();
        var admin = await _api.SignedInAdmin();
        await Report(ada, "Verified one", "Long Road");
        await Report(ada, "Verified two", "LONG ROAD");
        await Report(ada, "Not checked", "Other Road");
        await Report(ada, "Repaired one", "Long Road");
        await Report(ada, "Rejected one", "Fake Road");
        await _api.QueryAsync(db => db.Hazards
            .ExecuteUpdateAsync(set => set.SetProperty(hazard => hazard.State, "Lagos")));
        await Decide(admin, "Verified one", "Verified");
        await Decide(admin, "Verified two", "Verified");
        await Decide(admin, "Rejected one", "Rejected");
        await Decide(admin, "Repaired one", "Verified");
        _api.Clock.Advance(TimeSpan.FromDays(4));
        await Review(admin, await Find("Repaired one"), "Verified", "Resolved");

        var insights = await admin.GetFromJsonAsync<JsonElement>("/api/admin/insights");

        var totals = insights.GetProperty("totals");
        Assert.Equal(1, totals.GetProperty("notVerified").GetInt32());
        Assert.Equal(2, totals.GetProperty("verifiedOpen").GetInt32());
        Assert.Equal(1, totals.GetProperty("resolved").GetInt32());
        Assert.Equal(1, totals.GetProperty("rejected").GetInt32());
        var road = Assert.Single(insights.GetProperty("roads").EnumerateArray());
        Assert.Equal(2, road.GetProperty("verifiedOpen").GetInt32());
        Assert.Equal(6, road.GetProperty("score").GetInt32());
        var state = Assert.Single(insights.GetProperty("states").EnumerateArray());
        Assert.Equal("Lagos", state.GetProperty("state").GetString());
        Assert.Equal(4, insights.GetProperty("repairs").GetProperty("medianDays").GetDouble());
        Assert.Equal(2, insights.GetProperty("repairs").GetProperty("stillOpen").GetInt32());

        var recent = await admin.GetFromJsonAsync<JsonElement>("/api/admin/insights?days=1");
        Assert.Equal(0, recent.GetProperty("totals").GetProperty("verifiedOpen").GetInt32());
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await admin.GetAsync("/api/admin/insights?days=0")).StatusCode);
    }

    [Fact]
    public async Task Insights_count_types_severities_and_months()
    {
        var ada = await _api.SignedIn();
        var admin = await _api.SignedInAdmin();
        async Task<JsonElement> Get(string query = "") =>
            await admin.GetFromJsonAsync<JsonElement>("/api/admin/insights" + query);
        static List<string> Groups(JsonElement insights, string name) =>
            [.. insights.GetProperty(name).EnumerateArray().Select(item =>
                $"{item.GetProperty("name")} {item.GetProperty("notVerified")} "
                + $"{item.GetProperty("verifiedOpen")} {item.GetProperty("resolved")}")];
        static List<string> Months(JsonElement insights) =>
            [.. insights.GetProperty("months").EnumerateArray().Select(item =>
                $"{item.GetProperty("month")} {item.GetProperty("reported")} {item.GetProperty("resolved")}")];

        Assert.Empty(Months(await Get()));

        await Report(ada, "Old pothole");
        await Report(ada, "Repaired one");
        await Report(ada, "Rejected one");
        await Report(ada, "New flood");
        await Decide(admin, "Rejected one", "Rejected");
        await Decide(admin, "Repaired one", "Verified", "Resolved");

        var nigeria = TimeSpan.FromHours(1);
        var now = _api.Clock.GetUtcNow().ToOffset(nigeria);
        var month = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, nigeria);
        Task Made(string title, DateTimeOffset at) => _api.QueryAsync(async db => await db.Hazards
            .Where(hazard => hazard.Reports.Any(report => report.Title == title))
            .ExecuteUpdateAsync(set => set.SetProperty(hazard => hazard.CreatedAt, at.ToUniversalTime())));
        string Name(int back) => month.AddMonths(-back).ToString("yyyy-MM-dd");

        // Half past midnight in Nigeria is still the month before in UTC
        await Made("Old pothole", month.AddMonths(-2).AddMinutes(30));
        await Made("Repaired one", month.AddMonths(-2).AddDays(3));
        await Made("New flood", now);
        await _api.QueryAsync(async db => await db.Hazards
            .Where(hazard => hazard.Reports.Any(report => report.Title == "New flood"))
            .ExecuteUpdateAsync(set => set
                .SetProperty(hazard => hazard.CategoryId, 4)
                .SetProperty(hazard => hazard.Severity, HazardSeverity.Critical)));

        var all = await Get();
        Assert.Equal(["Pothole 1 0 1", "Flooding 1 0 0"], Groups(all, "types"));
        Assert.Equal(["Critical 1 0 0", "High 1 0 1", "Moderate 0 0 0", "Low 0 0 0"], Groups(all, "severities"));
        Assert.Equal([$"{Name(2)} 2 0", $"{Name(1)} 0 0", $"{Name(0)} 1 1"], Months(all));

        // The period changes the breakdowns, but never the months
        var recent = await Get("?days=1");
        Assert.Equal(["Flooding 1 0 0"], Groups(recent, "types"));
        Assert.Equal(Months(all), Months(recent));

        await Made("Old pothole", month.AddMonths(-20));
        var long_ = Months(await Get());
        Assert.Equal(12, long_.Count);
        Assert.Equal($"{Name(11)} 0 0", long_[0]);
        Assert.Equal($"{Name(2)} 1 0", long_[9]);
    }

    [Fact]
    public async Task An_admin_can_fill_in_a_missing_state()
    {
        await Report(await _api.SignedIn(), "Somewhere else");
        var admin = await _api.SignedInAdmin();
        var missing = await admin.GetFromJsonAsync<JsonElement>("/api/admin/insights/without-state");
        var hazardId = Assert.Single(missing.EnumerateArray()).GetProperty("id").GetString();

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/admin/insights/state", new { hazardId, state = "Texas" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await admin.PostAsJsonAsync("/api/admin/insights/state", new { hazardId, state = "Lagos State" })).StatusCode);
        // Known states are not changed
        await admin.PostAsJsonAsync("/api/admin/insights/state", new { hazardId, state = "Kano" });

        var insights = await admin.GetFromJsonAsync<JsonElement>("/api/admin/insights");
        Assert.Equal(0, insights.GetProperty("withoutState").GetInt32());
        Assert.Equal("Lagos", insights.GetProperty("states")[0].GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("Federal Capital Territory", "FCT Abuja")]
    [InlineData("lagos state", "Lagos")]
    [InlineData("Niger", "Niger")]
    [InlineData("Ouémé", null)]
    [InlineData(null, null)]
    public void States_have_one_spelling(string? text, string? state) =>
        Assert.Equal(state, fove_backend.Services.Places.NigerianStates.Find(text));
}
