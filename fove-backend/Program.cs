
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
using fove_backend.Services.Trips;
using fove_backend.Services.Weather;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// PostgreSQL connection
var connectionString = builder.Configuration
    .GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "Database connection string was not configured.");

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

    // This is an API: answer with a status code instead of redirecting to a page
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

// Recheck each session against the database every minute, so suspending a user
// or changing a password ends existing sessions quickly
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
builder.Services.AddScoped<EmailVerificationService>();
builder.Services.AddScoped<RegistrationService>();
builder.Services.AddScoped<LoginService>();

// Hazard reporting
builder.Services.AddScoped<HazardReportService>();
builder.Services.AddScoped<ReportPhotoService>();
builder.Services.AddSingleton<PhotoProcessor>();
builder.Services.AddSingleton<IPhotoStorage, LocalPhotoStorage>();
builder.Services.AddScoped<HazardMapService>();
builder.Services.AddScoped<HazardReviewService>();
builder.Services.AddScoped<UserListService>();
builder.Services.AddScoped<UserSuspensionService>();

// Weather (no API key needed)
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<IWeatherService, OpenMeteoWeatherService>(client =>
{
    client.BaseAddress = new Uri("https://api.open-meteo.com/");
    client.Timeout = TimeSpan.FromSeconds(8);
});

// Place names and photos (no API key needed). Both ask callers to identify
// themselves, so set ExternalServices:UserAgent to include a contact address.
builder.Services.AddHttpClient<PlaceSearchService>((services, client) =>
    SetUpPlaceClient(services, client, "https://photon.komoot.io/"));
builder.Services.AddHttpClient<PlacePhotoService>((services, client) =>
    SetUpPlaceClient(services, client, "https://en.wikipedia.org/"));
builder.Services.AddHttpClient<NamedPhotoService>((services, client) =>
    SetUpPlaceClient(services, client, "https://commons.wikimedia.org/"));

// Routes (no API key needed). The public server asks apps to identify themselves.
builder.Services.AddScoped<TripService>();
builder.Services.AddHttpClient<RouteService>((services, client) =>
{
    var settings = services.GetRequiredService<IConfiguration>();
    SetUpPlaceClient(
        services,
        client,
        settings.GetValue("ExternalServices:RoutingUrl", "https://valhalla1.openstreetmap.de/"));
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.Add(
        "X-Client-Id",
        settings.GetValue("ExternalServices:ClientId", "road-hazard-map"));
});

static void SetUpPlaceClient(IServiceProvider services, HttpClient client, string address)
{
    client.BaseAddress = new Uri(address);
    client.Timeout = TimeSpan.FromSeconds(8);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(
        services.GetRequiredService<IConfiguration>()
            .GetValue("ExternalServices:UserAgent", "road-hazard-map/1.0"));
}

builder.Services
    .AddHttpClient<IEmailService, BrevoEmailService>(client =>
    {
        client.BaseAddress = new Uri("https://api.brevo.com/");
        client.Timeout = TimeSpan.FromSeconds(10);
    })
    .RedactLoggedHeaders(["api-key"]);

// Rate limiting: auth requests per IP address, everything else per signed-in user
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

    AddHourlyUserLimit(ReportsController.CreateRateLimitPolicy, "RateLimiting:ReportsPerHour", 30);
    AddHourlyUserLimit(ReportsController.PhotoRateLimitPolicy, "RateLimiting:PhotosPerHour", 120);

    AddHourlyUserLimit(WeatherController.RateLimitPolicy, "RateLimiting:WeatherPerHour", 300);
    AddHourlyUserLimit(PlacesController.RateLimitPolicy, "RateLimiting:PlacesPerHour", 900);
    AddHourlyUserLimit(TripsController.RateLimitPolicy, "RateLimiting:TripsPerHour", 300);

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

// CORS: only the listed frontend origins may call the API with cookies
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

// Return errors as standard JSON (RFC 9457) without internal details
builder.Services.AddProblemDetails();

// Controllers and OpenAPI
builder.Services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        // Send and accept enum names such as "High", never numbers
        options.JsonSerializerOptions.Converters.Add(
            new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));

        // Keep C# type names out of error messages for malformed JSON
        options.AllowInputFormatterExceptionMessages = false;
    });
builder.Services.AddOpenApi();

// "make-admin someone@example.com" changes one account and stops. No web server starts.
var isAdminCommand = args is [AdminCommand.Make or AdminCommand.Remove, _];
if (isAdminCommand)
{
    builder.Logging.ClearProviders();
}

var app = builder.Build();

if (isAdminCommand)
{
    return await AdminCommand.RunAsync(app.Services, args[0], args[1], Console.Out);
}

// HTTP pipeline
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Local development runs over HTTP, where a redirect would break browser requests
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseCors(FrontendCorsPolicy);

app.UseAuthentication();

// After authentication, so report limits can be counted per user
app.UseRateLimiter();

app.UseAuthorization();

app.MapControllers();

app.Run();
return 0;
