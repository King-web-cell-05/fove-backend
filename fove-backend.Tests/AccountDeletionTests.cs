using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.EntityFrameworkCore;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class AccountDeletionTests : IDisposable
{
    private const string Email = "ada@example.com";
    private const string Password = "Str0ng!pass";

    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private static Task<HttpResponseMessage> Delete(HttpClient client, string password = Password) =>
        client.PostAsJsonAsync("/api/auth/delete-account", new { password });

    private static Task<HttpResponseMessage> Login(HttpClient client, string email = Email) =>
        client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });

    private Task<int> CountUsers() => _api.QueryAsync(db => db.Users.CountAsync());

    [Fact]
    public async Task Only_a_signed_in_user_can_delete_and_only_their_own_account()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Delete(_api.HttpsClient())).StatusCode);

        var ada = await _api.SignedIn();
        await _api.SignedIn("bola@example.com");
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(ada)).StatusCode);

        Assert.Equal(
            "bola@example.com",
            await _api.QueryAsync(db => db.Users.Select(user => user.Email).SingleAsync()));
    }

    [Fact]
    public async Task The_person_is_gone_but_the_hazard_stays_without_a_name()
    {
        var ada = await _api.SignedIn();
        await Submit(ada);
        var hazardId = await _api.QueryAsync(db => db.Hazards.Select(h => h.Id).SingleAsync());
        await _api.QueryAsync(async db =>
        {
            db.HazardConfirmations.Add(new HazardConfirmation
            {
                HazardId = hazardId,
                UserId = await db.Users.Select(user => user.Id).SingleAsync(),
                StillThere = true
            });
            db.EmailVerificationCodes.Add(new EmailVerificationCode
            {
                UserId = await db.Users.Select(user => user.Id).SingleAsync(),
                CodeHash = "hash"
            });
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.NoContent, (await Delete(ada)).StatusCode);

        Assert.Equal(0, await CountUsers());
        Assert.Equal(0, await _api.QueryAsync(db => db.HazardConfirmations.CountAsync()));
        Assert.Equal(0, await _api.QueryAsync(db => db.EmailVerificationCodes.CountAsync()));
        Assert.Null(await _api.QueryAsync(db =>
            db.HazardReports.Select(report => report.ReporterId).SingleAsync()));

        // Admins can still open and decide about it, and nobody gets an email
        _api.EmailQueue.Added.Clear();
        var admin = await Admin();
        var details = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/hazards/{hazardId}");
        Assert.Equal(
            JsonValueKind.Null,
            details.GetProperty("reports")[0].GetProperty("reporterName").ValueKind);
        Assert.Contains("\"changedBy\":null", details.GetRawText());

        var review = await admin.PostAsJsonAsync(
            $"/api/admin/hazards/{hazardId}/review",
            new { currentStatus = "Submitted", status = "Verified", categoryId = 1, severity = "High" });
        Assert.True(review.IsSuccessStatusCode);
        Assert.Empty(_api.EmailQueue.Added);
    }

    [Fact]
    public async Task Several_people_who_reported_the_same_hazard_can_all_leave()
    {
        var ada = await _api.SignedIn();
        var bola = await _api.SignedIn("bola@example.com");
        await Submit(ada);
        var joined = Valid();
        joined["hazardId"] = await _api.QueryAsync(db => db.Hazards.Select(h => h.Id).SingleAsync());
        Assert.Equal(
            HttpStatusCode.Created,
            (await bola.PostAsJsonAsync("/api/reports", joined)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Delete(ada)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(bola)).StatusCode);
        Assert.Equal(2, await _api.QueryAsync(db => db.HazardReports.CountAsync()));
    }

    [Fact]
    public async Task Every_session_ends_and_the_email_can_register_again()
    {
        var phone = await _api.SignedIn();
        var laptop = _api.HttpsClient();
        await Login(laptop);

        Assert.Equal(HttpStatusCode.NoContent, (await Delete(phone)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/reports")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.GetAsync("/api/auth/me")).StatusCode);
        _api.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.GetAsync("/api/reports")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(phone)).StatusCode);

        var again = await _api.SignedIn();
        var reports = await again.GetFromJsonAsync<JsonElement>("/api/reports");
        Assert.Equal(0, reports.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task The_person_gets_a_notice()
    {
        await Delete(await _api.SignedIn());

        var email = Assert.Single(_api.EmailQueue.Added);
        Assert.Equal(Email, email.ToAddress);
        Assert.Equal("Your FOVE Road Sense account was deleted", email.Subject);
    }

    [Fact]
    public async Task Wrong_passwords_delete_nothing_and_lock_the_account()
    {
        var ada = await _api.SignedIn();
        var wrong = await Delete(ada, "Wrong1!pass");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var body = await wrong.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty("Password", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await Delete(ada, "")).StatusCode);

        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Delete(ada, "Wrong1!pass");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Delete(ada)).StatusCode);
        Assert.Equal(1, await CountUsers());
        Assert.Empty(_api.EmailQueue.Added);
    }

    [Fact]
    public async Task Admins_and_suspended_people_cannot_delete_their_account()
    {
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(await Admin())).StatusCode);

        var ada = await _api.SignedIn();
        await _api.QueryAsync(db => db.Users
            .Where(user => user.Email == Email)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsSuspended, true)));
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(ada)).StatusCode);

        Assert.Equal(2, await CountUsers());
    }

    private async Task<HttpClient> Admin()
    {
        const string email = "staff@example.com";
        var client = await _api.SignedIn(email);
        Assert.Equal(
            0,
            await AdminCommand.RunAsync(_api.Services, AdminCommand.Make, email, new StringWriter()));
        await Login(client, email);
        return client;
    }
}
