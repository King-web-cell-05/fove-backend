using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class AdminTests : IDisposable
{
    private const string AdminEmail = "staff@example.com";

    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private async Task<(int Code, string Output)> Run(string command, string email)
    {
        var output = new StringWriter();
        var code = await AdminCommand.RunAsync(_api.Services, command, email, output);
        return (code, output.ToString());
    }

    private async Task<HttpClient> Admin()
    {
        var client = await _api.SignedIn(AdminEmail);
        Assert.Equal(0, (await Run(AdminCommand.Make, AdminEmail)).Code);
        // The role is in the session from the next sign-in
        var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { email = AdminEmail, password = "Str0ng!pass" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return client;
    }

    private Task<Guid> HazardId() => _api.QueryAsync(db => db.Hazards.Select(h => h.Id).SingleAsync());

    private static Task<HttpResponseMessage> Review(
        HttpClient client,
        Guid id,
        string from,
        string to,
        int categoryId = 1,
        string severity = "High") =>
        client.PostAsJsonAsync(
            $"/api/admin/hazards/{id}/review",
            new { currentStatus = from, status = to, categoryId, severity });

    [Fact]
    public async Task Only_admins_can_use_any_admin_address()
    {
        var user = await _api.SignedIn();
        await Submit(user);
        var id = await HazardId();
        string[] addresses = ["", "/counts", $"/{id}", $"/{id}/photos/{Guid.NewGuid()}"];

        foreach (var (client, expected) in new[]
        {
            (_api.HttpsClient(), HttpStatusCode.Unauthorized),
            (user, HttpStatusCode.Forbidden)
        })
        {
            foreach (var address in addresses)
            {
                Assert.Equal(
                    expected,
                    (await client.GetAsync($"/api/admin/hazards{address}")).StatusCode);
            }

            Assert.Equal(expected, (await Review(client, id, "Submitted", "Verified")).StatusCode);
        }

        Assert.Equal(
            HazardStatus.Submitted,
            await _api.QueryAsync(db => db.Hazards.Select(h => h.Status).SingleAsync()));
    }

    [Fact]
    public async Task Only_admins_can_see_users()
    {
        var user = await _api.SignedIn();
        foreach (var address in new[] { "/api/admin/users", "/api/admin/users/counts" })
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await _api.HttpsClient().GetAsync(address)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(address)).StatusCode);
        }
    }

    [Fact]
    public async Task Admins_see_verified_and_unverified_users()
    {
        var ada = await _api.SignedIn();
        await Submit(ada);
        await _api.SignedIn("new@example.com");
        await _api.QueryAsync(db => db.Users
            .Where(user => user.Email == "new@example.com")
            .ExecuteUpdateAsync(set => set
                .SetProperty(user => user.EmailConfirmed, false)
                .SetProperty(user => user.FullName, "Bola Ade")));
        var admin = await Admin();

        async Task<string[]> Emails(string query)
        {
            var page = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/users{query}");
            return [.. page.GetProperty("items").EnumerateArray()
                .Select(user => user.GetProperty("email").GetString()!)];
        }

        // Newest first
        Assert.Equal([AdminEmail, "new@example.com", "ada@example.com"], await Emails(""));
        Assert.Equal(["new@example.com"], await Emails("?verified=false"));
        Assert.Equal([AdminEmail, "ada@example.com"], await Emails("?verified=true"));
        Assert.Equal(["new@example.com"], await Emails("?search=bola"));
        Assert.Equal(["ada@example.com"], await Emails("?search=ADA@"));
        Assert.Empty(await Emails("?search=%25"));
        Assert.Equal(["new@example.com"], await Emails("?page=2&pageSize=1"));

        var counts = await admin.GetFromJsonAsync<JsonElement>("/api/admin/users/counts");
        Assert.Equal(3, counts.GetProperty("total").GetInt32());
        Assert.Equal(1, counts.GetProperty("unverified").GetInt32());

        var response = await admin.GetAsync("/api/admin/users");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stamp", text, StringComparison.OrdinalIgnoreCase);
        var items = JsonDocument.Parse(text).RootElement.GetProperty("items");
        Assert.True(items[0].GetProperty("isAdmin").GetBoolean());
        Assert.False(items[2].GetProperty("isAdmin").GetBoolean());
        Assert.Equal(1, items[2].GetProperty("reportCount").GetInt32());
    }

    private Task<string> UserId(string email) => _api.QueryAsync(db =>
        db.Users.Where(user => user.Email == email).Select(user => user.Id).SingleAsync());

    private static Task<HttpResponseMessage> Suspend(HttpClient client, string id, bool suspended) =>
        client.PostAsJsonAsync($"/api/admin/users/{id}/suspension", new { suspended });

    [Fact]
    public async Task Suspending_signs_a_user_out_and_restoring_lets_them_back_in()
    {
        var ada = await _api.SignedIn();
        await Submit(ada);
        var id = await UserId("ada@example.com");
        var admin = await Admin();
        var login = new { email = "ada@example.com", password = "Str0ng!pass" };

        Assert.Equal(HttpStatusCode.NoContent, (await Suspend(admin, id, true)).StatusCode);
        // Doing it twice is harmless
        Assert.Equal(HttpStatusCode.NoContent, (await Suspend(admin, id, true)).StatusCode);
        _api.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Unauthorized, (await ada.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await ada.PostAsJsonAsync("/api/auth/login", login)).StatusCode);
        // Their reports are kept
        Assert.Equal(1, await _api.QueryAsync(db => db.HazardReports.CountAsync()));

        Assert.Equal(HttpStatusCode.NoContent, (await Suspend(admin, id, false)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await ada.PostAsJsonAsync("/api/auth/login", login)).StatusCode);
    }

    [Fact]
    public async Task Admins_cannot_be_suspended_and_users_cannot_suspend()
    {
        var ada = await _api.SignedIn();
        var admin = await Admin();
        var adminId = await UserId(AdminEmail);

        Assert.Equal(HttpStatusCode.Conflict, (await Suspend(admin, adminId, true)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Suspend(ada, adminId, true)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Suspend(_api.HttpsClient(), adminId, true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Suspend(admin, "nobody", true)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync(
                $"/api/admin/users/{await UserId("ada@example.com")}/suspension",
                new { })).StatusCode);

        Assert.False(await _api.QueryAsync(db => db.Users.AnyAsync(user => user.IsSuspended)));
    }

    [Fact]
    public async Task Inspectors_are_not_admins()
    {
        var client = await _api.SignedIn();
        using (var scope = _api.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync("ada@example.com");
            await users.AddToRoleAsync(user!, AppRoles.Inspector);
        }

        await client.PostAsJsonAsync(
            "/api/auth/login",
            new { email = "ada@example.com", password = "Str0ng!pass" });
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await client.GetAsync("/api/admin/hazards")).StatusCode);
    }

    [Fact]
    public async Task The_command_refuses_unknown_unverified_and_suspended_accounts()
    {
        Assert.Equal(1, (await Run(AdminCommand.Make, "nobody@example.com")).Code);

        await _api.SignedIn("new@example.com");
        await _api.QueryAsync(db => db.Users.ExecuteUpdateAsync(
            set => set.SetProperty(user => user.EmailConfirmed, false)));
        Assert.Contains("not verified", (await Run(AdminCommand.Make, "new@example.com")).Output);

        await _api.QueryAsync(db => db.Users.ExecuteUpdateAsync(set => set
            .SetProperty(user => user.EmailConfirmed, true)
            .SetProperty(user => user.IsSuspended, true)));
        Assert.Contains("suspended", (await Run(AdminCommand.Make, "new@example.com")).Output);

        Assert.Equal(0, await _api.QueryAsync(db => db.UserRoles.CountAsync()));
    }

    [Fact]
    public async Task Removing_an_admin_ends_the_session()
    {
        var admin = await Admin();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/admin/hazards")).StatusCode);

        Assert.Equal(0, (await Run(AdminCommand.Remove, AdminEmail)).Code);
        Assert.Equal(1, (await Run(AdminCommand.Remove, AdminEmail)).Code);
        _api.Clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await admin.GetAsync("/api/admin/hazards")).StatusCode);
    }

    [Fact]
    public async Task An_admin_verifies_and_corrects_a_hazard()
    {
        var ada = await _api.SignedIn();
        var report = await Submit(ada);
        var admin = await Admin();
        var id = await HazardId();

        var waiting = await admin.GetFromJsonAsync<JsonElement>("/api/admin/hazards");
        Assert.Equal("Deep pothole", waiting.GetProperty("items")[0].GetProperty("title").GetString());

        // A moment later, so that the history has a clear order
        _api.Clock.Advance(TimeSpan.FromSeconds(5));
        var response = await Review(admin, id, "Submitted", "Verified", categoryId: 4, severity: "Critical");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var hazard = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Verified", hazard.GetProperty("status").GetString());
        Assert.Equal("Flooding", hazard.GetProperty("category").GetString());
        Assert.Equal("Critical", hazard.GetProperty("severity").GetString());
        // What the reporter said stays the same
        Assert.Equal("High", hazard.GetProperty("reports")[0].GetProperty("severity").GetString());
        Assert.Equal(2, hazard.GetProperty("statusHistory").GetArrayLength());
        Assert.Equal("Verified", hazard.GetProperty("statusHistory")[1].GetProperty("status").GetString());

        // The reporter and the map see the decision
        var own = await ada.GetFromJsonAsync<JsonElement>(
            $"/api/reports/{report.GetProperty("id").GetString()}");
        Assert.Equal("Verified", own.GetProperty("status").GetString());
        var map = await ada.GetFromJsonAsync<JsonElement>(
            "/api/hazards?south=6&west=3&north=7&east=4&stage=Verified");
        Assert.Equal(1, map.GetProperty("hazards").GetArrayLength());

        var counts = await admin.GetFromJsonAsync<JsonElement>("/api/admin/hazards/counts");
        Assert.Equal(0, counts.GetProperty("waiting").GetInt32());
        Assert.Equal(1, counts.GetProperty("verified").GetInt32());
    }

    [Fact]
    public async Task Correcting_details_alone_adds_no_history()
    {
        await Submit(await _api.SignedIn());
        var admin = await Admin();
        var response = await Review(
            admin,
            await HazardId(),
            "Submitted",
            "Submitted",
            severity: "Low");
        var hazard = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Low", hazard.GetProperty("severity").GetString());
        Assert.Equal(1, hazard.GetProperty("statusHistory").GetArrayLength());
    }

    [Fact]
    public async Task Impossible_late_and_invalid_decisions_change_nothing()
    {
        await Submit(await _api.SignedIn());
        var admin = await Admin();
        var id = await HazardId();

        Assert.Equal(
            HttpStatusCode.Conflict,
            (await Review(admin, id, "Submitted", "Resolved")).StatusCode);
        // Based on a status that is not true
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await Review(admin, id, "UnderReview", "Rejected")).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Review(admin, id, "Submitted", "Verified", categoryId: 99)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Review(admin, id, "Submitted", "Fixed")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Review(admin, Guid.NewGuid(), "Submitted", "Verified")).StatusCode);

        var hazard = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/hazards/{id}");
        Assert.Equal("Submitted", hazard.GetProperty("status").GetString());
        Assert.Equal(1, hazard.GetProperty("statusHistory").GetArrayLength());
    }

    [Fact]
    public async Task Admins_can_open_photos_only_through_the_right_hazard()
    {
        var ada = await _api.SignedIn();
        var report = await Submit(ada);
        using var bitmap = new SKBitmap(40, 30);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        var content = new ByteArrayContent(data.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        var upload = await ada.PostAsync(
            $"/api/reports/{report.GetProperty("id").GetString()}/photos",
            content);
        var photoId = (await upload.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString();
        var admin = await Admin();

        var photo = await admin.GetAsync($"/api/admin/hazards/{await HazardId()}/photos/{photoId}");
        Assert.Equal("image/jpeg", photo.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await admin.GetAsync($"/api/admin/hazards/{Guid.NewGuid()}/photos/{photoId}")).StatusCode);
    }
}
