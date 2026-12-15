using System.Net;
using fove_backend.Configuration;
using fove_backend.Services.Email;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace fove_backend.Tests;

public class EmailTests
{
    private static readonly EmailMessage Message =
        VerificationEmail.Create("ada@example.com", "Ada", "123456", 5);

    private static BrevoEmailService CreateService(StubHandler handler, string apiKey = "test-key") =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.brevo.com/") },
            Options.Create(new BrevoOptions
            {
                ApiKey = apiKey,
                SenderName = "FOVE Road Sense",
                SenderEmail = "sender@example.com"
            }),
            NullLogger<BrevoEmailService>.Instance);

    [Fact]
    public async Task Brevo_receives_the_expected_request()
    {
        var handler = new StubHandler(HttpStatusCode.Created);

        Assert.True(await CreateService(handler).SendAsync(Message, default));
        Assert.Equal("https://api.brevo.com/v3/smtp/email", handler.Url);
        Assert.Equal("test-key", handler.ApiKey);
        Assert.Contains("\"to\":[{\"email\":\"ada@example.com\"}]", handler.Body);
        Assert.Contains("\"htmlContent\"", handler.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_Brevo_error_returns_false(HttpStatusCode status) =>
        Assert.False(await CreateService(new StubHandler(status)).SendAsync(Message, default));

    [Fact]
    public async Task Missing_configuration_returns_false_without_calling_Brevo()
    {
        var handler = new StubHandler(HttpStatusCode.Created);

        Assert.False(await CreateService(handler, apiKey: "").SendAsync(Message, default));
        Assert.Null(handler.Url);
    }

    [Fact]
    public void Names_are_encoded_in_the_html_email()
    {
        var email = VerificationEmail.Create(
            "ada@example.com", "<img src=x onerror=alert(1)>", "123456", 5);

        Assert.DoesNotContain("<img", email.HtmlBody);
        Assert.Contains("123456", email.HtmlBody);
    }

    private class StubHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public string? Url { get; private set; }
        public string? ApiKey { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Url = request.RequestUri!.ToString();
            ApiKey = request.Headers.GetValues("api-key").Single();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }
}
