using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using fove_backend.Services;
using fove_backend.Services.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class CrowdTests : IDisposable
{
    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private Task<Guid> HazardId() => _api.QueryAsync(db => db.Hazards.Select(h => h.Id).SingleAsync());

    private Task<HttpClient> User(string name) => _api.SignedIn($"{name}@example.com");

    private async Task<HttpClient> Admin()
    {
        var client = await User("staff");
        await AdminCommand.RunAsync(
            _api.Services, AdminCommand.Make, "staff@example.com", TextWriter.Null);
        await client.PostAsJsonAsync(
            "/api/auth/login",
            new { email = "staff@example.com", password = "Str0ng!pass" });
        return client;
    }

    private static Task<JsonElement> Same(
        HttpClient client, double latitude = 6.5244, int categoryId = 1) =>
        client.GetFromJsonAsync<JsonElement>(
            $"/api/hazards/same?latitude={latitude}&longitude=3.3792&categoryId={categoryId}");

    private static Task<HttpResponseMessage> Join(
        HttpClient client, Guid hazardId, double latitude = 6.5244)
    {
        var report = Valid("Same hole");
        report["hazardId"] = hazardId;
        report["latitude"] = latitude;
        return client.PostAsJsonAsync("/api/reports", report);
    }

    private static Task<HttpResponseMessage> Answer(HttpClient client, Guid id, bool stillThere) =>
        client.PostAsJsonAsync($"/api/hazards/{id}/confirmation", new { stillThere });

    private static Task<HttpResponseMessage> Review(
        HttpClient admin, Guid id, string from, string to, bool stillThere = false) =>
        admin.PostAsJsonAsync(
            $"/api/admin/hazards/{id}/review",
            new { currentStatus = from, status = to, categoryId = 1, severity = "High", stillThere });

    private static async Task<JsonElement> OnMap(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>(
            "/api/hazards?south=6&west=3&north=7&east=4")).GetProperty("hazards")[0];

    [Fact]
    public async Task The_same_hazard_is_found_only_when_close_open_and_of_the_same_kind()
    {
        var ada = await User("ada");
        var bola = await User("bola");
        await Submit(ada);

        // 0.0005 degrees is about 56 m, 0.0012 about 133 m
        var match = Assert.Single((await Same(bola, 6.5249)).EnumerateArray());
        Assert.InRange(match.GetProperty("distanceMetres").GetInt32(), 50, 60);
        Assert.Equal(JsonValueKind.Null, match.GetProperty("ownReportId").ValueKind);
        Assert.False(match.TryGetProperty("title", out _));
        Assert.Equal(
            JsonValueKind.String,
            (await Same(ada))[0].GetProperty("ownReportId").ValueKind);

        Assert.Equal(0, (await Same(bola, 6.5256)).GetArrayLength());
        Assert.Equal(0, (await Same(bola, categoryId: 2)).GetArrayLength());

        await _api.QueryAsync(db => db.Hazards.ExecuteUpdateAsync(
            set => set.SetProperty(h => h.Status, HazardStatus.Resolved)));
        Assert.Equal(0, (await Same(bola)).GetArrayLength());
    }

    [Fact]
    public async Task A_second_report_joins_the_hazard()
    {
        await Submit(await User("ada"));
        var bola = await User("bola");
        var id = await HazardId();

        Assert.Equal(HttpStatusCode.Created, (await Join(bola, id)).StatusCode);

        Assert.Equal(1, await _api.QueryAsync(db => db.Hazards.CountAsync()));
        Assert.Equal(2, await _api.QueryAsync(db => db.HazardReports.CountAsync()));
        Assert.Equal(2, (await OnMap(bola)).GetProperty("reportCount").GetInt32());
        var own = await bola.GetFromJsonAsync<JsonElement>("/api/reports");
        Assert.Equal("Same hole", own.GetProperty("items")[0].GetProperty("title").GetString());
    }

    [Fact]
    public async Task Joining_twice_too_far_away_or_after_closing_is_refused()
    {
        var ada = await User("ada");
        await Submit(ada);
        var bola = await User("bola");
        var id = await HazardId();

        Assert.Equal(HttpStatusCode.Conflict, (await Join(ada, id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Join(bola, id, 6.6)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Join(bola, Guid.NewGuid())).StatusCode);
        await _api.QueryAsync(db => db.Hazards.ExecuteUpdateAsync(
            set => set.SetProperty(h => h.Status, HazardStatus.Rejected)));
        Assert.Equal(HttpStatusCode.Conflict, (await Join(bola, id)).StatusCode);
        Assert.Equal(1, await _api.QueryAsync(db => db.HazardReports.CountAsync()));
    }

    [Fact]
    public async Task Each_person_has_one_answer_and_can_change_it()
    {
        var ada = await User("ada");
        await Submit(ada);
        var id = await HazardId();

        await Answer(ada, id, true);
        await Answer(ada, id, true);
        var counts = await (await Answer(ada, id, false)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, counts.GetProperty("stillThere").GetInt32());
        Assert.Equal(1, counts.GetProperty("gone").GetInt32());
        Assert.False((await OnMap(ada)).GetProperty("myAnswer").GetBoolean());
    }

    [Fact]
    public async Task Answers_need_a_user_and_an_open_hazard()
    {
        var ada = await User("ada");
        await Submit(ada);
        var id = await HazardId();

        Assert.Equal(HttpStatusCode.Unauthorized, (await Answer(_api.HttpsClient(), id, true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Answer(ada, Guid.NewGuid(), true)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await ada.PostAsJsonAsync($"/api/hazards/{id}/confirmation", new { })).StatusCode);
        await _api.QueryAsync(db => db.Hazards.ExecuteUpdateAsync(
            set => set.SetProperty(h => h.Status, HazardStatus.Resolved)));
        Assert.Equal(HttpStatusCode.Conflict, (await Answer(ada, id, true)).StatusCode);
    }

    [Fact]
    public async Task Three_people_can_raise_doubt_but_only_an_admin_decides()
    {
        var ada = await User("ada");
        await Submit(ada);
        var id = await HazardId();
        var admin = await Admin();
        HttpClient[] others = [await User("b"), await User("c"), await User("d")];

        await Answer(others[0], id, false);
        await Answer(others[1], id, false);
        Assert.False((await OnMap(ada)).GetProperty("mayBeFixed").GetBoolean());
        await Answer(others[2], id, false);

        var onMap = await OnMap(ada);
        Assert.True(onMap.GetProperty("mayBeFixed").GetBoolean());
        Assert.Equal("Reported", onMap.GetProperty("stage").GetString());
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/admin/hazards?stage=MaybeFixed");
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
        var counts = await admin.GetFromJsonAsync<JsonElement>("/api/admin/hazards/counts");
        Assert.Equal(1, counts.GetProperty("maybeFixed").GetInt32());

        // The admin checked it, and it is still there
        await Answer(ada, id, true);
        var response = await Review(admin, id, "Submitted", "Submitted", stillThere: true);
        var hazard = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(hazard.GetProperty("mayBeFixed").GetBoolean());
        Assert.Equal(1, hazard.GetProperty("stillThere").GetInt32());
        Assert.Equal(0, hazard.GetProperty("gone").GetInt32());

        // After a repair everything starts over
        await Review(admin, id, "Submitted", "Verified");
        await Review(admin, id, "Verified", "Resolved");
        Assert.Equal(0, await _api.QueryAsync(db => db.HazardConfirmations.CountAsync()));
    }

    [Fact]
    public async Task Every_reporter_hears_about_decisions_once()
    {
        await Submit(await User("ada"), "<b>Deep</b> hole");
        var id = await HazardId();
        await Join(await User("bola"), id);
        await Join(await User("suspended"), id);
        await _api.QueryAsync(db => db.Users
            .Where(user => user.Email == "suspended@example.com")
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsSuspended, true)));
        var admin = await Admin();

        await Review(admin, id, "Submitted", "UnderReview");
        Assert.Empty(_api.EmailQueue.Added);

        await Review(admin, id, "UnderReview", "Verified");
        Assert.Equal(
            ["ada@example.com", "bola@example.com"],
            _api.EmailQueue.Added.Select(email => email.ToAddress).Order());
        var first = _api.EmailQueue.Added.Single(email => email.ToAddress == "ada@example.com");
        Assert.Equal("Your report was verified", first.Subject);
        Assert.DoesNotContain("<b>Deep", first.HtmlBody);

        // A correction or a refused decision is no news
        await Review(admin, id, "Verified", "Verified");
        await Review(admin, id, "Submitted", "Rejected");
        Assert.Equal(2, _api.EmailQueue.Added.Count);
    }

    [Fact]
    public async Task The_queue_goes_on_after_an_email_that_fails()
    {
        var sender = new OneBadEmail();
        await using var services = new ServiceCollection()
            .AddSingleton<IEmailService>(sender)
            .BuildServiceProvider();
        using var queue = new EmailQueue(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<EmailQueue>.Instance);

        await queue.StartAsync(default);
        queue.Add(new EmailMessage("bad@example.com", "", "", ""));
        queue.Add(new EmailMessage("good@example.com", "", "", ""));

        Assert.Equal(
            "good@example.com",
            await sender.Sent.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        await queue.StopAsync(default);
    }

    private sealed class OneBadEmail : IEmailService
    {
        public TaskCompletionSource<string> Sent { get; } = new();

        public Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (message.ToAddress.StartsWith("bad"))
            {
                throw new InvalidOperationException();
            }

            Sent.TrySetResult(message.ToAddress);
            return Task.FromResult(true);
        }
    }
}
