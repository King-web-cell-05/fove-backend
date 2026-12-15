using System.Text.RegularExpressions;
using fove_backend.Data;
using fove_backend.Services.Email;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace fove_backend.Tests;

/// <summary>
/// Runs the real API with three replacements: an in-memory SQLite database, a
/// fake email sender and a clock the tests control. The "Testing" environment
/// means User Secrets (the real database and Brevo key) are never loaded.
/// </summary>
public class FoveApiFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public FakeEmailService Email { get; } = new();

    public TestClock Clock { get; } = new();

    public int AuthRequestsPerMinute { get; init; } = 1000;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();

        builder.UseEnvironment("Testing");
        builder.UseSetting("EmailVerification:HashKey", new string('t', 48));
        builder.UseSetting(
            "RateLimiting:AuthRequestsPerMinute",
            AuthRequestsPerMinute.ToString());

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));

            services.RemoveAll<IEmailService>();
            services.AddSingleton<IEmailService>(Email);

            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);

            using var scope = services.BuildServiceProvider().CreateScope();
            scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .Database.EnsureCreated();
        });
    }

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        using var scope = Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _connection.Dispose();
    }
}

public class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

public class FakeEmailService : IEmailService
{
    public List<EmailMessage> Sent { get; } = [];

    public bool Fails { get; set; }

    public bool Throws { get; set; }

    public string LastCode =>
        Regex.Match(Sent[^1].TextBody, @"code is (\d{6})").Groups[1].Value;

    public Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (Throws)
        {
            throw new InvalidOperationException("secret internal detail");
        }

        if (!Fails)
        {
            Sent.Add(message);
        }

        return Task.FromResult(!Fails);
    }
}
