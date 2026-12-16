using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Tests;

public sealed class RegistrationTests : IDisposable
{
    private const string Email = "ada@example.com";
    private const string Password = "Str0ng!pass";

    private readonly FoveApiFactory _api = new();
    private readonly HttpClient _client;

    public RegistrationTests() => _client = _api.CreateClient();

    public void Dispose() => _api.Dispose();

    private string _token = "";

    private async Task<HttpResponseMessage> Register(
        string email = Email,
        string password = Password,
        string? confirm = null,
        string fullName = "Ada Obi",
        bool acceptTerms = true)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            fullName,
            email,
            password,
            confirmPassword = confirm ?? password,
            acceptTerms,
            role = "Admin",
            emailConfirmed = true
        });
        if (response.StatusCode == HttpStatusCode.Created)
        {
            var body = JsonSerializer.Deserialize<JsonElement>(
                await response.Content.ReadAsStringAsync());
            _token = body.GetProperty("ownerToken").GetString()!;
        }
        return response;
    }

    private Task<HttpResponseMessage> Verify(string code, string email = Email) =>
        _client.PostAsJsonAsync("/api/auth/verify-email", new { email, code, ownerToken = _token });

    private Task<HttpResponseMessage> Resend(string email = Email) =>
        _client.PostAsJsonAsync("/api/auth/resend-verification", new { email });

    private string WrongCode => _api.Email.LastCode == "000000" ? "111111" : "000000";

    private Task<ApplicationUser> GetUser() =>
        _api.QueryAsync(db => db.Users.AsNoTracking().SingleAsync());

    [Fact]
    public async Task Register_creates_an_unverified_user_with_only_the_User_role()
    {
        var response = await Register();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var user = await GetUser();
        Assert.False(user.EmailConfirmed);
        Assert.NotEqual(Password, user.PasswordHash);

        var roles = await _api.QueryAsync(db =>
            (from userRole in db.UserRoles
             join role in db.Roles on userRole.RoleId equals role.Id
             select role.Name).ToListAsync());
        Assert.Equal([AppRoles.User], roles);
    }

    [Fact]
    public async Task The_code_is_stored_only_as_a_hash_and_never_returned()
    {
        var response = await Register();
        var code = _api.Email.LastCode;

        var stored = await _api.QueryAsync(db => db.EmailVerificationCodes.SingleAsync());
        Assert.Equal(64, stored.CodeHash.Length);
        Assert.DoesNotContain(code, stored.CodeHash);
        Assert.DoesNotContain(code, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("short1!", "Password")]
    [InlineData("alllowercase1!", "Password")]
    [InlineData("NoDigits!!", "Password")]
    [InlineData("NoSymbol123", "Password")]
    public async Task Weak_passwords_are_rejected(string password, string field)
    {
        var response = await Register(password: password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _));
        Assert.Empty(_api.Email.Sent);
    }

    [Fact]
    public async Task Invalid_details_are_rejected()
    {
        HttpResponseMessage[] responses =
        [
            await Register(email: "not-an-email"),
            await Register(confirm: "Different1!"),
            await Register(fullName: "   "),
            await Register(acceptTerms: false)
        ];

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
        Assert.Equal(0, await _api.QueryAsync(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task A_verified_email_cannot_register_again_in_any_letter_case()
    {
        await Register();
        await Verify(_api.Email.LastCode);
        _api.Clock.Advance(TimeSpan.FromMinutes(2));

        var response = await Register(email: Email.ToUpperInvariant());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await _api.QueryAsync(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task Registering_again_before_verifying_replaces_the_password()
    {
        await Register(password: "Attacker1!");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Register()).StatusCode);

        _api.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Created, (await Register()).StatusCode);

        var user = await GetUser();
        var hasher = new PasswordHasher<ApplicationUser>();
        Assert.Equal(
            PasswordVerificationResult.Failed,
            hasher.VerifyHashedPassword(user, user.PasswordHash!, "Attacker1!"));
        Assert.NotEqual(
            PasswordVerificationResult.Failed,
            hasher.VerifyHashedPassword(user, user.PasswordHash!, Password));
    }

    [Fact]
    public async Task The_correct_code_verifies_the_email_once()
    {
        await Register();
        var code = _api.Email.LastCode;

        Assert.Equal(HttpStatusCode.OK, (await Verify(code)).StatusCode);
        Assert.True((await GetUser()).EmailConfirmed);
        Assert.Equal(HttpStatusCode.BadRequest, (await Verify(code)).StatusCode);
    }

    [Fact]
    public async Task An_expired_code_is_rejected()
    {
        await Register();
        _api.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Verify(_api.Email.LastCode)).StatusCode);
        Assert.False((await GetUser()).EmailConfirmed);
    }

    [Fact]
    public async Task The_correct_code_stops_working_after_five_wrong_attempts()
    {
        await Register();
        for (var i = 0; i < 5; i++)
        {
            await Verify(WrongCode);
        }

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await Verify(_api.Email.LastCode)).StatusCode);
        Assert.False((await GetUser()).EmailConfirmed);
    }

    [Fact]
    public async Task A_code_does_not_work_for_another_account()
    {
        await Register();
        var code = _api.Email.LastCode;
        await Register(email: "bola@example.com");

        if (code != _api.Email.LastCode)
        {
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await Verify(code, "bola@example.com")).StatusCode);
        }
    }

    [Fact]
    public async Task Resending_waits_for_the_cooldown_and_replaces_the_old_code()
    {
        await Register();
        var first = _api.Email.LastCode;

        var early = await Resend();
        Assert.Equal(HttpStatusCode.TooManyRequests, early.StatusCode);
        var body = await early.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(60, body.GetProperty("retryAfterSeconds").GetInt32());

        _api.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Accepted, (await Resend()).StatusCode);

        var second = _api.Email.LastCode;
        if (first != second)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Verify(first)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await Verify(second)).StatusCode);
    }

    [Fact]
    public async Task At_most_five_codes_are_sent_per_hour()
    {
        await Register();
        for (var i = 0; i < 6; i++)
        {
            _api.Clock.Advance(TimeSpan.FromSeconds(61));
            await Resend();
        }
        Assert.Equal(5, _api.Email.Sent.Count);

        _api.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(HttpStatusCode.Accepted, (await Resend()).StatusCode);
        Assert.Equal(6, _api.Email.Sent.Count);
    }

    [Fact]
    public async Task Resending_to_an_unknown_email_looks_normal_but_sends_nothing()
    {
        Assert.Equal(
            HttpStatusCode.Accepted,
            (await Resend("nobody@example.com")).StatusCode);
        Assert.Empty(_api.Email.Sent);
    }

    [Fact]
    public async Task A_failed_email_keeps_the_account_and_allows_an_immediate_retry()
    {
        _api.Email.Fails = true;
        var response = await Register();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(body.GetProperty("emailSent").GetBoolean());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Resend()).StatusCode);

        _api.Email.Fails = false;
        Assert.Equal(HttpStatusCode.Accepted, (await Resend()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Verify(_api.Email.LastCode)).StatusCode);
    }

    [Fact]
    public async Task Unexpected_errors_do_not_reveal_internal_details()
    {
        _api.Email.Throws = true;
        var response = await Register();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Too_many_requests_from_one_address_are_blocked()
    {
        using var api = new FoveApiFactory { AuthRequestsPerMinute = 2 };
        var client = api.CreateClient();
        var request = new { email = "nobody@example.com" };

        await client.PostAsJsonAsync("/api/auth/resend-verification", request);
        await client.PostAsJsonAsync("/api/auth/resend-verification", request);
        var third = await client.PostAsJsonAsync("/api/auth/resend-verification", request);

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Contains("Too many attempts", await third.Content.ReadAsStringAsync());
    }
}
