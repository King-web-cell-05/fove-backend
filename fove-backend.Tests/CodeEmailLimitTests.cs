using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace fove_backend.Tests;

public class CodeEmailLimitTests
{
    private const string Key = "a-key-only-the-website-has";

    private static FoveApiFactory Api(int perVisitor = 100, int perDay = 100, int kept = 0) => new()
    {
        Settings = new()
        {
            ["Website:ProxyKey"] = Key,
            ["EmailVerification:MaxCodesPerVisitorPerHour"] = perVisitor.ToString(),
            ["EmailVerification:MaxCodesPerDay"] = perDay.ToString(),
            ["EmailVerification:CodesKeptForResets"] = kept.ToString()
        }
    };

    private static async Task<HttpStatusCode> Post(
        FoveApiFactory api,
        string path,
        object body,
        string visitor = "1.1.1.1")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/auth/{path}")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-Fove-Proxy-Key", Key);
        request.Headers.Add("X-Fove-Visitor-Ip", visitor);
        return (await api.HttpsClient().SendAsync(request)).StatusCode;
    }

    private static Task<HttpStatusCode> Register(
        FoveApiFactory api,
        string name,
        string visitor = "1.1.1.1") =>
        Post(api, "register", new
        {
            fullName = "Ada Obi",
            email = $"{name}@example.com",
            password = "Str0ng!pass",
            confirmPassword = "Str0ng!pass",
            acceptTerms = true
        }, visitor);

    private static Task<HttpStatusCode> Forgot(
        FoveApiFactory api,
        string name,
        string visitor = "1.1.1.1") =>
        Post(api, "forgot-password", new { email = $"{name}@example.com" }, visitor);

    [Fact]
    public async Task One_visitor_cannot_register_address_after_address()
    {
        using var api = Api(perVisitor: 2);
        Assert.Equal(HttpStatusCode.Created, await Register(api, "one"));
        Assert.Equal(HttpStatusCode.Created, await Register(api, "two"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Register(api, "three"));

        // Refused before an account was made
        Assert.Equal(2, await api.QueryAsync(db => db.Users.CountAsync()));
        Assert.Equal(2, api.Email.Sent.Count);

        Assert.Equal(HttpStatusCode.Created, await Register(api, "four", "2.2.2.2"));

        api.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.Created, await Register(api, "three"));
    }

    [Fact]
    public async Task Addresses_of_one_ipv6_connection_count_as_one_visitor()
    {
        using var api = Api(perVisitor: 1);
        Assert.Equal(HttpStatusCode.Created, await Register(api, "one", "2001:db8:1:1::1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Register(api, "two", "2001:db8:1:1:ffff::9"));
        Assert.Equal(HttpStatusCode.Created, await Register(api, "three", "2001:db8:1:2::1"));
    }

    [Fact]
    public async Task Sign_ups_leave_part_of_the_daily_total_for_password_resets()
    {
        using var api = Api(perDay: 4, kept: 2);
        Assert.Equal(HttpStatusCode.Created, await Register(api, "one", "1.1.1.1"));
        Assert.Equal(HttpStatusCode.Created, await Register(api, "two", "2.2.2.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Register(api, "three", "3.3.3.3"));
        Assert.Equal(
            HttpStatusCode.TooManyRequests,
            await Post(api, "resend-verification", new { email = "one@example.com" }));

        await api.QueryAsync(db => db.Users.ExecuteUpdateAsync(
            set => set.SetProperty(user => user.EmailConfirmed, true)));
        api.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Accepted, await Forgot(api, "one"));
        Assert.Equal(HttpStatusCode.Accepted, await Forgot(api, "two"));
        Assert.Equal(4, api.Email.Sent.Count);

        // The same answer whether or not the account exists
        Assert.Equal(HttpStatusCode.TooManyRequests, await Forgot(api, "one", "4.4.4.4"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Forgot(api, "nobody", "4.4.4.4"));

        api.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(HttpStatusCode.Created, await Register(api, "three"));
    }

    [Fact]
    public async Task Emails_that_were_not_sent_do_not_count()
    {
        using var api = Api(perVisitor: 1);
        api.Email.Fails = true;
        Assert.Equal(HttpStatusCode.Created, await Register(api, "one"));
        Assert.Equal(HttpStatusCode.Accepted, await Forgot(api, "nobody"));

        api.Email.Fails = false;
        Assert.Equal(HttpStatusCode.Created, await Register(api, "two"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Register(api, "three"));
    }

    [Fact]
    public async Task Requests_that_arrive_together_cannot_pass_the_limit()
    {
        using var api = Api(perDay: 3);
        var limits = api.Services.GetRequiredService<fove_backend.Services.CodeEmailLimits>();
        var taken = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(
            () => limits.Take(fove_backend.Services.CodePurpose.VerifyEmail))));
        Assert.Equal(3, taken.Count(item => item is not null));
    }
}
