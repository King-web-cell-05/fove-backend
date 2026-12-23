using System.Text.RegularExpressions;
using fove_backend.Data;
using fove_backend.Services;
using fove_backend.Services.Email;
using fove_backend.Services.Photos;
using fove_backend.Services.Places;
using fove_backend.Services.Push;
using fove_backend.Services.Trips;
using fove_backend.Services.Weather;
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

    /// <summary>Emails that the real API sends in the background.</summary>
    public FakeEmailQueue EmailQueue { get; } = new();

    public TestClock Clock { get; } = new();

    public FakeServer Weather { get; } = new();

    public FakeServer Places { get; } = new();

    public FakeServer Photos { get; } = new();

    public FakeServer NamedPhotos { get; } = new();

    public FakeServer Routes { get; } = new();

    /// <summary>Stands in for Google, Apple and the others.</summary>
    public FakeServer Push { get; } = new();

    /// <summary>Hazards that the real API looks at in the background.</summary>
    public FakeNewsQueue News { get; } = new();

    public int AuthRequestsPerMinute { get; init; } = 1000;

    /// <summary>Extra settings, as a server would give them.</summary>
    public Dictionary<string, string> Settings { get; init; } = [];

    /// <summary>Stands in for Supabase when Settings switch it on.</summary>
    public HttpMessageHandler? PhotoServer { get; init; }

    public string PhotoFolder { get; } =
        Path.Combine(Path.GetTempPath(), $"fove-tests-{Guid.NewGuid():N}");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();

        builder.UseEnvironment("Testing");
        builder.UseSetting("EmailVerification:HashKey", new string('t', 48));
        builder.UseSetting("PhotoStorage:Path", PhotoFolder);
        builder.UseSetting(
            "RateLimiting:AuthRequestsPerMinute",
            AuthRequestsPerMinute.ToString());

        foreach (var (name, value) in Settings)
        {
            builder.UseSetting(name, value);
        }

        builder.ConfigureServices(services =>
        {
            if (PhotoServer is not null)
            {
                services.AddHttpClient<IPhotoStorage, SupabasePhotoStorage>()
                    .ConfigurePrimaryHttpMessageHandler(() => PhotoServer);
            }

            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options
                .UseSqlite(_connection)
                .ReplaceService<IModelCustomizer, SqliteDates>());

            services.RemoveAll<IEmailService>();
            services.AddSingleton<IEmailService>(Email);

            services.RemoveAll<IEmailQueue>();
            services.AddSingleton<IEmailQueue>(EmailQueue);

            services.RemoveAll<IHazardNewsQueue>();
            services.AddSingleton<IHazardNewsQueue>(News);

            // The real clients, but talking to fake servers
            services.AddHttpClient<IWeatherService, OpenMeteoWeatherService>()
                .ConfigurePrimaryHttpMessageHandler(() => Weather);
            services.AddHttpClient<PlaceSearchService>()
                .ConfigurePrimaryHttpMessageHandler(() => Places);
            services.AddHttpClient<PlacePhotoService>()
                .ConfigurePrimaryHttpMessageHandler(() => Photos);
            services.AddHttpClient<NamedPhotoService>()
                .ConfigurePrimaryHttpMessageHandler(() => NamedPhotos);
            services.AddHttpClient<RouteService>()
                .ConfigurePrimaryHttpMessageHandler(() => Routes);
            services.AddHttpClient<PushSender>()
                .ConfigurePrimaryHttpMessageHandler(() => Push);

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
        if (Directory.Exists(PhotoFolder))
        {
            Directory.Delete(PhotoFolder, recursive: true);
        }
    }
}

public class FakeServer : HttpMessageHandler
{
    public List<string> Requests { get; } = [];

    public List<byte[]> Bodies { get; } = [];

    public Func<HttpResponseMessage> Respond { get; set; } =
        () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);

    /// <summary>One answer per request, in order. The last one repeats.</summary>
    public void Says(params string[] answers)
    {
        var queue = new Queue<string>(answers);
        Respond = () => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(
                queue.Count > 1 ? queue.Dequeue() : queue.Peek(),
                System.Text.Encoding.UTF8,
                "application/json")
        };
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!.AbsoluteUri);
        Bodies.Add(request.Content is null
            ? []
            : await request.Content.ReadAsByteArrayAsync(cancellationToken));
        return Respond();
    }
}

public class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

public class FakeNewsQueue : IHazardNewsQueue
{
    public List<HazardNews> Added { get; } = [];

    public void Add(HazardNews news) => Added.Add(news);
}

public class FakeEmailQueue : IEmailQueue
{
    public List<EmailMessage> Added { get; } = [];

    public void Add(EmailMessage message) => Added.Add(message);
}

public class FakeEmailService : IEmailService
{
    public List<EmailMessage> Sent { get; } = [];

    public bool Fails { get; set; }

    public bool Throws { get; set; }

    public string LastCode =>
        Regex.Match(Sent[^1].TextBody, @"code is (\d+)").Groups[1].Value;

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
