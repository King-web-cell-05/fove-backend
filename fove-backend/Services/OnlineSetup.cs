using fove_backend.Data;
using fove_backend.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace fove_backend.Services;

/// <summary>What a server online needs, and a development computer does not.</summary>
public static class OnlineSetup
{
    private static readonly string[] RequiredSettings =
    [
        WebsiteOnly.KeySetting,
        "PhotoStorage:SupabaseUrl",
        "PhotoStorage:SupabaseKey",
        "Brevo:ApiKey",
        "Brevo:SenderName",
        "Brevo:SenderEmail"
    ];

    /// <summary>
    /// Always encrypts, and stays under the 15 connections of a free Supabase
    /// database even while a new version replaces the old one.
    /// </summary>
    public static string ConnectionString(string connectionString)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.MaxPoolSize = Math.Min(settings.MaxPoolSize, 7);
        settings.GssEncryptionMode = GssEncryptionMode.Disable;
        if (settings.SslMode < SslMode.Require)
        {
            settings.SslMode = SslMode.Require;
        }

        return settings.ConnectionString;
    }

    /// <summary>Stops a half configured server, instead of losing photos or emails later.</summary>
    public static void CheckSettings(IConfiguration configuration)
    {
        var missing = RequiredSettings
            .Where(name => string.IsNullOrWhiteSpace(configuration[name]))
            .ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"These settings are missing: {string.Join(", ", missing)}");
        }
    }

    public static async Task RunAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;

        if (app.Configuration.GetValue("Database:UpdateOnStart", false))
        {
            await services.GetRequiredService<AppDbContext>().Database.MigrateAsync();
        }

        await MakeFirstAdminAsync(app, services);
    }

    /// <summary>
    /// Free servers have no terminal for "make-admin". Only whoever controls the server
    /// can set Admin:FirstEmail, and it does nothing once there is an admin.
    /// </summary>
    private static async Task MakeFirstAdminAsync(WebApplication app, IServiceProvider services)
    {
        var email = app.Configuration["Admin:FirstEmail"];
        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        if ((await users.GetUsersInRoleAsync(AppRoles.Admin)).Count > 0)
        {
            return;
        }

        using var output = new StringWriter();
        await AdminCommand.RunAsync(app.Services, AdminCommand.Make, email, output);
        app.Logger.LogInformation("First admin: {Result}", output.ToString().Trim());
    }
}
