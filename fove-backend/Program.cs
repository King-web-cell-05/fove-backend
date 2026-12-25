
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using fove_backend.Configuration;
using fove_backend.Controllers;
using fove_backend.Data;
using fove_backend.Models;
using fove_backend.Services;
using fove_backend.Services.Email;
using fove_backend.Services.Photos;
using fove_backend.Services.Places;
using fove_backend.Services.Push;
using fove_backend.Services.Trips;
using fove_backend.Services.Weather;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// PostgreSQL connection
var connectionString = builder.Configuration
    .GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "Database connection string was not configured.");

if (!builder.Environment.IsDevelopment())
{
    connectionString = OnlineSetup.ConnectionString(connectionString);

    // These keys protect login cookies. Servers online lose their files at every
    // restart, which would sign everyone out, so keep the keys in the database.
    builder.Services.AddDataProtection()
        .SetApplicationName("fove-backend")
        .PersistKeysToDbContext<AppDbContext>();
}

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// ASP.NET Core Identity
builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.User.RequireUniqueEmail = true;

        // The username is the email, which is validated separately.
        options.User.AllowedUserNameCharacters = string.Empty;

        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireNonAlphanumeric = true;

        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager<FoveSignInManager>()
    .AddDefaultTokenProviders();

// Session cookie
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "fove.session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;

    options.ExpireTimeSpan = TimeSpan.FromDays(7);
    options.SlidingExpiration = true;

    // This is an API: answer with a status code instead of redirecting to a page.
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };

    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});

// Every endpoint needs a signed-in user, unless it says [AllowAnonymous].
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

// Recheck each session against the database every minute.
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
    options.ValidationInterval = TimeSpan.FromMinutes(1));

// Registration and email verification
builder.Services
    .AddOptions<EmailVerificationOptions>()
    .BindConfiguration(EmailVerificationOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<BrevoOptions>()
    .BindConfiguration(BrevoOptions.SectionName);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<CodeEmailLimits>();
builder.Services.AddScoped<EmailVerificationService>();
builder.Services.AddScoped<RegistrationService>();
builder.Services.AddScoped<LoginService>();
builder.Services.AddScoped<PasswordResetService>();
builder.Services.AddScoped<AccountDeletionService>();

// Hazard reporting
builder.Services.AddScoped<HazardReportService>();
builder.Services.AddScoped<ReportPhotoService>();
builder.Services.AddSingleton<PhotoProcessor>();
if (builder.Configuration["PhotoStorage:SupabaseUrl"] is { Length: > 0 } supabaseUrl)
{
    builder.Services
        .AddHttpClient<IPhotoStorage, SupabasePhotoStorage>(client =>
        {
            client.BaseAddress = new Uri(supabaseUrl.Trim());
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.Add(
                "apikey",
                builder.Configuration["PhotoStorage:SupabaseKey"]?.Trim());
        })
        .RedactLoggedHeaders(["apikey"]);
}
else
{
    builder.Services.AddSingleton<IPhotoStorage, LocalPhotoStorage>();
}

builder.Services.AddScoped<HazardMapService>();
builder.Services.AddScoped<HazardCrowdService>();
builder.Services.AddScoped<HazardReviewService>();
builder.Services.AddScoped<UserListService>();
builder.Services.AddScoped<ReporterTrustService>();
builder.Services.AddScoped<InsightsService>();
builder.Services.AddScoped<SavedService>();

// Alerts about hazards on saved routes
builder.Services.AddSingleton<PushKeys>();
builder.Services.AddScoped<PushDeviceService>();
builder.Services.AddHttpClient<PushSender>(client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
    // The address of a device is private, and this client would write it to the log
    .RemoveAllLoggers();
builder.Services.AddScoped<HazardNewsService>();
builder.Services.AddSingleton<HazardNewsQueue>();
builder.Services.AddSingleton<IHazardNewsQueue>(services => services.GetRequiredService<HazardNewsQueue>());
builder.Services.AddHostedService(services => services.GetRequiredService<HazardNewsQueue>());
builder.Services.AddScoped<UserSuspensionService>();

// Weather
// People choose what is cached, so it must not be able to fill the memory.
builder.Services.AddMemoryCache(options => options.SizeLimit = 10_000);

builder.Services.AddHttpClient<IWeatherService, OpenMeteoWeatherService>(client =>
{
    client.BaseAddress = new Uri("https://api.open-meteo.com/");
    client.Timeout = TimeSpan.FromSeconds(8);
});

// Place names and photos
builder.Services.AddHttpClient<PlaceSearchService>((services, client) =>
{
    SetUpPlaceClient(services, client, "https://photon.komoot.io/");

    // People wait for this while typing. The website has another way after 5 seconds.
    client.Timeout = TimeSpan.FromSeconds(4);
});

builder.Services.AddHttpClient<PlacePhotoService>((services, client) =>
    SetUpPlaceClient(services, client, "https://en.wikipedia.org/"));

builder.Services.AddHttpClient<NamedPhotoService>((services, client) =>
    SetUpPlaceClient(services, client, "https://commons.wikimedia.org/"));

// Routes
builder.Services.AddScoped<TripService>();

builder.Services.AddHttpClient<RouteService>((services, client) =>
{
    var settings = services.GetRequiredService<IConfiguration>();

    SetUpPlaceClient(
        services,
        client,
        settings.GetValue(
            "ExternalServices:RoutingUrl",
            "https://valhalla1.openstreetmap.de/"));

    client.Timeout = TimeSpan.FromSeconds(15);

    client.DefaultRequestHeaders.Add(
        "X-Client-Id",
        settings.GetValue("ExternalServices:ClientId", "road-hazard-map"));
});

static void SetUpPlaceClient(
    IServiceProvider services,
    HttpClient client,
    string address)
{
    client.BaseAddress = new Uri(address);
    client.Timeout = TimeSpan.FromSeconds(8);

    client.DefaultRequestHeaders.UserAgent.ParseAdd(
        services.GetRequiredService<IConfiguration>()
            .GetValue("ExternalServices:UserAgent", "road-hazard-map/1.0"));
}

// Email service
builder.Services.AddSingleton<EmailQueue>();
builder.Services.AddSingleton<IEmailQueue>(services => services.GetRequiredService<EmailQueue>());
builder.Services.AddHostedService(services => services.GetRequiredService<EmailQueue>());

builder.Services
    .AddHttpClient<IEmailService, BrevoEmailService>(client =>
    {
        client.BaseAddress = new Uri("https://api.brevo.com/");
        client.Timeout = TimeSpan.FromSeconds(10);
    })
    .RedactLoggedHeaders(["api-key"]);

// Rate limiting
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy(AuthController.RateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = context.RequestServices
                    .GetRequiredService<IConfiguration>()
                    .GetValue("RateLimiting:AuthRequestsPerMinute", 10),
                Window = TimeSpan.FromMinutes(1)
            }));

    AddHourlyUserLimit(
        ReportsController.CreateRateLimitPolicy,
        "RateLimiting:ReportsPerHour",
        30);

    AddHourlyUserLimit(
        ReportsController.PhotoRateLimitPolicy,
        "RateLimiting:PhotosPerHour",
        120);

    AddHourlyUserLimit(
        HazardsController.ConfirmRateLimitPolicy,
        "RateLimiting:ConfirmationsPerHour",
        120);

    AddHourlyUserLimit(
        HazardsController.ReadRateLimitPolicy,
        "RateLimiting:HazardReadsPerHour",
        2000);

    AddHourlyUserLimit(
        WeatherController.RateLimitPolicy,
        "RateLimiting:WeatherPerHour",
        300);

    AddHourlyUserLimit(
        PlacesController.RateLimitPolicy,
        "RateLimiting:PlacesPerHour",
        900);

    AddHourlyUserLimit(
        TripsController.RateLimitPolicy,
        "RateLimiting:TripsPerHour",
        300);

    AddHourlyUserLimit(
        SavedController.RateLimitPolicy,
        "RateLimiting:SavedPerHour",
        600);

    AddHourlyUserLimit(
        PushController.RateLimitPolicy,
        "RateLimiting:PushPerHour",
        60);

    void AddHourlyUserLimit(string policy, string setting, int defaultLimit) =>
        options.AddPolicy(policy, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = context.RequestServices
                        .GetRequiredService<IConfiguration>()
                        .GetValue(setting, defaultLimit),
                    Window = TimeSpan.FromHours(1)
                }));

    options.OnRejected = async (context, cancellationToken) =>
        await context.HttpContext.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too Many Requests",
                Detail = "Too many attempts. Please wait a while and try again."
            },
            options: null,
            contentType: "application/problem+json",
            cancellationToken);
});

// CORS
const string FrontendCorsPolicy = "Frontend";

var allowedOrigins = builder.Configuration
    .GetSection("Cors:Origins")
    .Get<string[]>() ?? [];

builder.Services.AddCors(options =>
    options.AddPolicy(FrontendCorsPolicy, policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials()));

// Standard API errors
builder.Services.AddProblemDetails();

// Controllers and JSON configuration
builder.Services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(
            new JsonStringEnumConverter(
                namingPolicy: null,
                allowIntegerValues: false));

        options.AllowInputFormatterExceptionMessages = false;
    });

// Swagger and API documentation
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Admin command
var isAdminCommand = args is [AdminCommand.Make or AdminCommand.Remove, _];

if (isAdminCommand)
{
    builder.Logging.ClearProviders();
}

var app = builder.Build();

if (isAdminCommand)
{
    return await AdminCommand.RunAsync(
        app.Services,
        args[0],
        args[1],
        Console.Out);
}

if (app.Environment.IsProduction())
{
    OnlineSetup.CheckSettings(app.Configuration);
    await OnlineSetup.RunAsync(app);
}

// HTTP pipeline
app.UseExceptionHandler();
app.UseWebsiteOnly();
app.UseStatusCodePages();

// Swagger UI - Development only
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();

    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint(
            "/swagger/v1/swagger.json",
            "FOVE Road Sense API v1");

        options.RoutePrefix = "swagger";
        options.DocumentTitle = "FOVE Road Sense API Documentation";
    });
}

// Answers hold personal details, so nothing may be kept unless an endpoint allows it.
app.Use((context, next) =>
{
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        if (headers.CacheControl.Count == 0)
        {
            headers.CacheControl = "no-store";
        }

        return Task.CompletedTask;
    });
    return next(context);
});

app.UseCors(FrontendCorsPolicy);

app.UseAuthentication();

// After authentication, so report limits can be counted per user.
app.UseRateLimiter();

app.UseAuthorization();

app.MapControllers();

// Lets the host see that the API is running
app.MapGet(WebsiteOnly.HealthPath, () => "OK").AllowAnonymous();

app.Run();
return 0;
