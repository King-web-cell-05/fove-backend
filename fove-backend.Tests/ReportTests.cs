using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;

using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class ReportTests : IDisposable
{
    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private HttpClient Client() => _api.HttpsClient();

    private Task<HttpClient> SignedIn(string email = "ada@example.com") => _api.SignedIn(email);

    private Task<int> HazardCount() => _api.QueryAsync(db => db.Hazards.CountAsync());

    [Fact]
    public async Task Submitting_a_report_stores_it_and_returns_where_to_find_it()
    {
        var client = await SignedIn();

        var response = await client.PostAsJsonAsync("/api/reports", Valid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var report = await client.GetFromJsonAsync<JsonElement>(response.Headers.Location);
        Assert.Equal("Deep pothole", report.GetProperty("title").GetString());
        Assert.Equal("Pothole", report.GetProperty("category").GetString());
        Assert.Equal("High", report.GetProperty("severity").GetString());
        Assert.Equal("Submitted", report.GetProperty("status").GetString());
        Assert.Equal("Ikorodu Road", report.GetProperty("roadName").GetString());
        Assert.Equal(6.5244, report.GetProperty("latitude").GetDouble());
        Assert.Equal(3.3792, report.GetProperty("longitude").GetDouble());

        var history = report.GetProperty("statusHistory");
        Assert.Equal(1, history.GetArrayLength());
        Assert.Equal("Submitted", history[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Reports_need_a_signed_in_user_but_categories_are_public()
    {
        var client = Client();

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/reports", Valid())).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/reports")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync($"/api/reports/{Guid.NewGuid()}")).StatusCode);

        var categories = await client.GetFromJsonAsync<JsonElement>("/api/reports/categories");
        Assert.Equal(5, categories.GetArrayLength());
        Assert.Equal(0, await HazardCount());
    }

    [Fact]
    public async Task A_user_cannot_choose_the_status_or_reporter()
    {
        var client = await SignedIn();
        var request = Valid();
        request["status"] = "Verified";
        request["reporterId"] = "someone-else";

        var response = await client.PostAsJsonAsync("/api/reports", request);
        var report = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("Submitted", report.GetProperty("status").GetString());
        var stored = await _api.QueryAsync(db => db.HazardReports.SingleAsync());
        Assert.NotEqual("someone-else", stored.ReporterId);
    }

    [Fact]
    public async Task Users_only_see_their_own_reports()
    {
        var ada = await SignedIn();
        var bola = await SignedIn("bola@example.com");
        var id = (await Submit(ada)).GetProperty("id").GetString();

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await bola.GetAsync($"/api/reports/{id}")).StatusCode);

        var list = await bola.GetFromJsonAsync<JsonElement>("/api/reports");
        Assert.Equal(0, list.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task The_list_is_newest_first_paged_and_filtered_by_status()
    {
        var client = await SignedIn();
        foreach (var title in new[] { "First report", "Second report", "Third report" })
        {
            await Submit(client, title);
            _api.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        var first = await client.GetFromJsonAsync<JsonElement>("/api/reports?pageSize=2");
        Assert.Equal(3, first.GetProperty("totalCount").GetInt32());
        Assert.Equal(
            ["Third report", "Second report"],
            first.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("title").GetString()));

        var second = await client.GetFromJsonAsync<JsonElement>("/api/reports?page=2&pageSize=2");
        Assert.Equal(
            "First report",
            Assert.Single(second.GetProperty("items").EnumerateArray())
                .GetProperty("title").GetString());

        await _api.QueryAsync(db => db.Hazards
            .Where(hazard => hazard.Reports.Any(report => report.Title == "First report"))
            .ExecuteUpdateAsync(set => set.SetProperty(
                hazard => hazard.Status,
                HazardStatus.Verified)));

        var verified = await client.GetFromJsonAsync<JsonElement>("/api/reports?status=Verified");
        Assert.Equal(1, verified.GetProperty("totalCount").GetInt32());
    }

    [Theory]
    [InlineData("title", "Hi")]
    [InlineData("title", "     ")]
    [InlineData("description", "Too short")]
    [InlineData("categoryId", 99)]
    [InlineData("categoryId", null)]
    [InlineData("severity", null)]
    [InlineData("latitude", null)]
    [InlineData("latitude", 51.5)]
    [InlineData("longitude", -0.12)]
    public async Task Invalid_details_are_rejected_with_the_field_named(string field, object? value)
    {
        var client = await SignedIn();
        var request = Valid();
        request[field] = value;

        var response = await client.PostAsJsonAsync("/api/reports", request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(
            body.GetProperty("errors").EnumerateObject(),
            error => error.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, await HazardCount());
    }

    [Theory]
    [InlineData("\"Extreme\"")]
    [InlineData("3")]
    public async Task An_unknown_severity_is_rejected_without_exposing_internals(string severity)
    {
        var client = await SignedIn();
        var json = JsonSerializer.Serialize(Valid()).Replace("\"High\"", severity);

        var response = await client.PostAsync(
            "/api/reports",
            new StringContent(json, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("fove_backend", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("status=Unknown")]
    [InlineData("status=42")]
    public async Task Invalid_list_options_are_rejected(string query)
    {
        var client = await SignedIn();

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.GetAsync($"/api/reports?{query}")).StatusCode);
    }

    [Fact]
    public async Task Each_user_has_their_own_hourly_report_limit()
    {
        var ada = await SignedIn();
        var bola = await SignedIn("bola@example.com");
        for (var i = 0; i < 30; i++)
        {
            await Submit(ada);
        }

        Assert.Equal(
            HttpStatusCode.TooManyRequests,
            (await ada.PostAsJsonAsync("/api/reports", Valid())).StatusCode);
        await Submit(bola);
    }

    [Fact]
    public async Task The_database_refuses_to_delete_a_user_who_has_reports()
    {
        await Submit(await SignedIn());

        await Assert.ThrowsAnyAsync<Exception>(() =>
            _api.QueryAsync(db => db.Users.ExecuteDeleteAsync()));
        Assert.Equal(1, await HazardCount());
    }
}
