using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using fove_backend.Services.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class SecurityTests : IDisposable
{
    private const string Email = "ada@example.com";
    private readonly FoveApiFactory _api = new();
    private readonly HttpClient _client;

    public SecurityTests() => _client = _api.CreateClient(
        new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    public void Dispose() => _api.Dispose();

    private async Task<string> Register(string password)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            fullName = "Ada Obi",
            email = Email,
            password,
            confirmPassword = password,
            acceptTerms = true
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Token(await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    private static string Token(JsonElement body) => body.GetProperty("ownerToken").GetString()!;

    private async Task<HttpStatusCode> Verify(object body) =>
        (await _client.PostAsJsonAsync("/api/auth/verify-email", body)).StatusCode;

    private Task<HttpResponseMessage> Login(string password) =>
        _client.PostAsJsonAsync("/api/auth/login", new { email = Email, password });

    [Fact]
    public async Task Nobody_can_confirm_an_account_that_has_a_strangers_password()
    {
        var mine = await Register("MyOwnPass1!");
        _api.Clock.Advance(TimeSpan.FromSeconds(61));
        await Register("Attacker1!");

        // The owner of the inbox types the newest code, which the stranger caused
        var code = _api.Email.LastCode;
        Assert.Equal(
            HttpStatusCode.BadRequest,
            await Verify(new { email = Email, code, ownerToken = mine }));
        Assert.Equal(HttpStatusCode.BadRequest, await Verify(new { email = Email, code }));
        Assert.Equal(HttpStatusCode.Forbidden, (await Login("Attacker1!")).StatusCode);

        // Registering again makes the account theirs
        _api.Clock.Advance(TimeSpan.FromSeconds(61));
        mine = await Register("MyOwnPass1!");
        Assert.Equal(
            HttpStatusCode.OK,
            await Verify(new { email = Email, code = _api.Email.LastCode, ownerToken = mine }));
        Assert.Equal(HttpStatusCode.OK, (await Login("MyOwnPass1!")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("Attacker1!")).StatusCode);
    }

    [Fact]
    public async Task Signing_in_before_verifying_gives_a_token_only_for_the_right_password()
    {
        await Register("MyOwnPass1!");
        Assert.DoesNotContain(
            "ownerToken",
            await (await Login("WrongPass1!")).Content.ReadAsStringAsync());

        var token = Token(await (await Login("MyOwnPass1!")).Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal(
            HttpStatusCode.OK,
            await Verify(new { email = Email, code = _api.Email.LastCode, ownerToken = token }));
    }

    [Fact]
    public async Task The_verification_email_holds_no_text_chosen_by_the_sender()
    {
        await _client.PostAsJsonAsync("/api/auth/register", new
        {
            fullName = "You won! Visit evil.example now",
            email = "stranger@example.com",
            password = "MyOwnPass1!",
            confirmPassword = "MyOwnPass1!",
            acceptTerms = true
        });

        var sent = Assert.Single(_api.Email.Sent);
        Assert.DoesNotContain("evil.example", sent.Subject + sent.HtmlBody + sent.TextBody);
    }

    /// <summary>Fails when a new endpoint is open by accident.</summary>
    [Fact]
    public void Only_these_endpoints_work_without_signing_in()
    {
        var open = _api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Order();

        Assert.Equal(
            [
                "/health",
                "api/auth/forgot-password",
                "api/auth/login",
                "api/auth/logout",
                "api/auth/register",
                "api/auth/resend-verification",
                "api/auth/reset-password",
                "api/auth/verify-email",
                "api/reports/categories"
            ],
            open);
    }

    [Fact]
    public async Task Every_admin_endpoint_refuses_visitors_and_normal_users()
    {
        var user = await _api.SignedIn(Email);
        var id = Guid.NewGuid();
        var admin = _api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith("api/admin"))
            .ToList();
        Assert.NotEmpty(admin);

        foreach (var endpoint in admin)
        {
            var path = "/" + System.Text.RegularExpressions.Regex.Replace(
                endpoint.RoutePattern.RawText!, @"\{[^}]+\}", id.ToString());
            var method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0];
            HttpRequestMessage Ask() => new(new HttpMethod(method), path)
            {
                Content = method == "POST" ? JsonContent.Create(new { }) : null
            };

            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(Ask())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.SendAsync(Ask())).StatusCode);
        }
    }

    [Fact]
    public async Task Answers_are_not_kept_and_carry_security_headers()
    {
        var response = await (await _api.SignedIn(Email)).GetAsync("/api/auth/me");

        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task The_database_refuses_a_second_report_by_the_same_person()
    {
        await Submit(await _api.SignedIn(Email));

        await Assert.ThrowsAsync<DbUpdateException>(() => _api.QueryAsync(async db =>
        {
            var first = await db.HazardReports.AsNoTracking().SingleAsync();
            first.Id = Guid.CreateVersion7();
            db.HazardReports.Add(first);
            return await db.SaveChangesAsync();
        }));
    }
}
