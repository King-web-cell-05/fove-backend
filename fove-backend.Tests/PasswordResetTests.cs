using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Tests;

public sealed class PasswordResetTests : IDisposable
{
    private const string Email = "ada@example.com";
    private const string Old = "Str0ng!pass";
    private const string New = "N3w!password";

    private readonly FoveApiFactory _api = new();
    private readonly HttpClient _client;

    public PasswordResetTests() => _client = _api.HttpsClient();

    public void Dispose() => _api.Dispose();

    private Task<HttpResponseMessage> Forgot(string email = Email) =>
        _client.PostAsJsonAsync("/api/auth/forgot-password", new { email });

    private Task<HttpResponseMessage> Reset(
        string code,
        string password = New,
        string email = Email,
        string? confirmPassword = null) =>
        _client.PostAsJsonAsync(
            "/api/auth/reset-password",
            new { email, code, password, confirmPassword = confirmPassword ?? password });

    private async Task<HttpStatusCode> Login(string password) =>
        (await _client.PostAsJsonAsync("/api/auth/login", new { email = Email, password })).StatusCode;

    private static string Other(string code) => code == "12345678" ? "87654321" : "12345678";

    [Fact]
    public async Task A_code_changes_the_password_once_and_ends_old_sessions()
    {
        var session = await _api.SignedIn();
        Assert.Equal(HttpStatusCode.Accepted, (await Forgot(" ADA@example.com ")).StatusCode);
        var code = _api.Email.LastCode;
        Assert.Equal(8, code.Length);
        Assert.Equal(Email, _api.Email.Sent[^1].ToAddress);

        Assert.Equal(HttpStatusCode.OK, (await Reset(code)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await Login(Old));
        Assert.Equal(HttpStatusCode.OK, await Login(New));
        Assert.Equal("Your FOVE Road Sense password was changed", _api.Email.Sent[^1].Subject);
        Assert.DoesNotContain(New, _api.Email.Sent[^1].TextBody);

        _api.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/api/auth/me")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await Reset(code, "An0ther!pass")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Login(New));
    }

    [Fact]
    public async Task The_code_is_never_stored()
    {
        await _api.SignedIn();
        await Forgot();
        var hash = await _api.QueryAsync(db =>
            db.EmailVerificationCodes.Select(code => code.CodeHash).SingleAsync());
        Assert.DoesNotContain(_api.Email.LastCode, hash);
    }

    [Fact]
    public async Task Codes_expire_after_ten_minutes()
    {
        await _api.SignedIn();
        await Forgot();
        _api.Clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(HttpStatusCode.BadRequest, (await Reset(_api.Email.LastCode)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Login(Old));
    }

    [Fact]
    public async Task Five_wrong_codes_block_the_right_one()
    {
        await _api.SignedIn();
        await Forgot();
        var code = _api.Email.LastCode;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Reset(Other(code))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Reset(code)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Login(Old));
    }

    [Fact]
    public async Task Only_the_newest_code_works_and_requests_are_limited()
    {
        await _api.SignedIn();
        await Forgot();
        var first = _api.Email.LastCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Forgot()).StatusCode);

        _api.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Accepted, (await Forgot()).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Reset(first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Reset(_api.Email.LastCode)).StatusCode);
    }

    [Fact]
    public async Task Weak_or_different_passwords_do_not_use_up_the_code()
    {
        await _api.SignedIn();
        await Forgot();
        var code = _api.Email.LastCode;

        for (var attempt = 0; attempt < 6; attempt++)
        {
            var weak = await Reset(code, "onlyletters");
            Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
            var body = await weak.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(body.GetProperty("errors").TryGetProperty("Password", out _));
        }

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Reset(code, confirmPassword: "Different1!")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Reset(code)).StatusCode);
    }

    [Fact]
    public async Task Unknown_unverified_and_suspended_accounts_get_no_email()
    {
        Assert.Equal(HttpStatusCode.Accepted, (await Forgot("nobody@example.com")).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Reset("12345678", email: "nobody@example.com")).StatusCode);

        await _api.SignedIn();
        await _api.QueryAsync(db => db.Users.ExecuteUpdateAsync(
            set => set.SetProperty(user => user.EmailConfirmed, false)));
        Assert.Equal(HttpStatusCode.Accepted, (await Forgot()).StatusCode);

        await _api.QueryAsync(db => db.Users.ExecuteUpdateAsync(set => set
            .SetProperty(user => user.EmailConfirmed, true)
            .SetProperty(user => user.IsSuspended, true)));
        Assert.Equal(HttpStatusCode.Accepted, (await Forgot()).StatusCode);

        Assert.Empty(_api.Email.Sent);
    }

    [Fact]
    public async Task Someone_elses_code_does_not_work()
    {
        await _api.SignedIn();
        await _api.SignedIn("bola@example.com");
        await Forgot("bola@example.com");

        Assert.Equal(HttpStatusCode.BadRequest, (await Reset(_api.Email.LastCode)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Login(Old));
    }

    [Fact]
    public async Task Resetting_opens_an_account_locked_by_wrong_passwords()
    {
        await _api.SignedIn();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Login("Wrong1!pass");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await Login(Old));
        await Forgot();
        await Reset(_api.Email.LastCode);
        Assert.Equal(HttpStatusCode.OK, await Login(New));
    }

    [Fact]
    public async Task A_failed_email_is_reported_and_can_be_retried_at_once()
    {
        await _api.SignedIn();
        _api.Email.Fails = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Forgot()).StatusCode);

        _api.Email.Fails = false;
        Assert.Equal(HttpStatusCode.Accepted, (await Forgot()).StatusCode);
    }
}
