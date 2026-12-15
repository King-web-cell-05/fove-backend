using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace fove_backend.Tests;

public sealed class LoginTests : IDisposable
{
    private const string Email = "ada@example.com";
    private const string Password = "Str0ng!pass";

    private readonly FoveApiFactory _api = new();
    private readonly HttpClient _client;

    // The session cookie is marked Secure, so the test client must use HTTPS.
    public LoginTests() => _client = _api.CreateClient(
        new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    public void Dispose() => _api.Dispose();

    private async Task CreateUser(bool verified = true, bool suspended = false)
    {
        using var scope = _api.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = Email,
            Email = Email,
            FullName = "Ada Obi",
            EmailConfirmed = verified,
            IsSuspended = suspended
        };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, AppRoles.User)).Succeeded);
    }

    private Task<HttpResponseMessage> Login(
        string password = Password,
        string email = Email,
        bool rememberMe = false) =>
        _client.PostAsJsonAsync("/api/auth/login", new { email, password, rememberMe });

    private async Task<HttpStatusCode> MeStatus() =>
        (await _client.GetAsync("/api/auth/me")).StatusCode;

    private static string? SessionCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.SingleOrDefault(value => value.StartsWith("fove.session="))
            : null;

    [Fact]
    public async Task Login_starts_a_session_and_logout_ends_it()
    {
        await CreateUser();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatus());

        var response = await Login(email: " ADA@example.com ");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var me = await _client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("Ada Obi", me.GetProperty("fullName").GetString());
        Assert.Equal("User", me.GetProperty("roles")[0].GetString());
        Assert.False(me.TryGetProperty("passwordHash", out _));

        var logout = await _client.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatus());
    }

    [Fact]
    public async Task The_session_cookie_is_protected_and_remember_me_controls_its_lifetime()
    {
        await CreateUser();

        var session = SessionCookie(await Login())!.ToLowerInvariant();
        Assert.Contains("httponly", session);
        Assert.Contains("secure", session);
        Assert.Contains("samesite=lax", session);
        Assert.DoesNotContain("expires", session);

        var remembered = SessionCookie(await Login(rememberMe: true))!.ToLowerInvariant();
        Assert.Contains("expires", remembered);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_get_the_same_answer()
    {
        await CreateUser();

        var wrong = await Login(password: "Wrong1!pass");
        var unknown = await Login(email: "nobody@example.com");

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);

        var wrongBody = await wrong.Content.ReadFromJsonAsync<JsonElement>();
        var unknownBody = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            wrongBody.GetProperty("detail").GetString(),
            unknownBody.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task An_unverified_user_cannot_sign_in()
    {
        await CreateUser(verified: false);

        var response = await Login();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("emailNotVerified", body.GetProperty("code").GetString());
        Assert.Null(SessionCookie(response));

        // Without the password, nothing about the account is revealed.
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Login(password: "Wrong1!pass")).StatusCode);
    }

    [Fact]
    public async Task A_suspended_user_cannot_sign_in()
    {
        await CreateUser(suspended: true);

        var response = await Login();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(SessionCookie(response));
    }

    [Fact]
    public async Task Suspending_a_user_ends_an_existing_session_within_a_minute()
    {
        await CreateUser();
        await Login();
        Assert.Equal(HttpStatusCode.OK, await MeStatus());

        await _api.QueryAsync(db => db.Users.ExecuteUpdateAsync(
            set => set.SetProperty(user => user.IsSuspended, true)));
        _api.Clock.Advance(TimeSpan.FromSeconds(61));

        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatus());
    }

    [Fact]
    public async Task A_session_expires_after_seven_idle_days()
    {
        await CreateUser();
        await Login(rememberMe: true);

        _api.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(HttpStatusCode.OK, await MeStatus());

        _api.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(HttpStatusCode.Unauthorized, await MeStatus());
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account()
    {
        await CreateUser();
        for (var i = 0; i < 5; i++)
        {
            await Login(password: "Wrong1!pass");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login()).StatusCode);
    }
}
