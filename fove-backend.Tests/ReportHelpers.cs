using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace fove_backend.Tests;

internal static class ReportHelpers
{
    private const string Password = "Str0ng!pass";

    public static HttpClient HttpsClient(this FoveApiFactory api) => api.CreateClient(
        new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    public static async Task<HttpClient> SignedIn(
        this FoveApiFactory api,
        string email = "ada@example.com")
    {
        using (var scope = api.Services.CreateScope())
        {
            var users = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                FullName = "Ada Obi",
                EmailConfirmed = true
            };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        }

        var client = api.HttpsClient();
        var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return client;
    }

    public static Dictionary<string, object?> Valid(string title = "Deep pothole") => new()
    {
        ["title"] = title,
        ["description"] = "Large pothole in the left lane.",
        ["categoryId"] = 1,
        ["severity"] = "High",
        ["roadName"] = " Ikorodu Road ",
        ["latitude"] = 6.5244,
        ["longitude"] = 3.3792
    };

    public static async Task<JsonElement> Submit(HttpClient client, string title = "Deep pothole")
    {
        var response = await client.PostAsJsonAsync("/api/reports", Valid(title));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public static async Task<HttpClient> SignedInAdmin(
        this FoveApiFactory api,
        string email = "staff@example.com")
    {
        var client = await api.SignedIn(email);
        Assert.Equal(
            0,
            await AdminCommand.RunAsync(api.Services, AdminCommand.Make, email, new StringWriter()));
        // The role is in the session from the next sign-in
        await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        return client;
    }

    public static async Task Review(HttpClient admin, Guid id, string from, string to) =>
        Assert.Equal(
            HttpStatusCode.OK,
            (await admin.PostAsJsonAsync(
                $"/api/admin/hazards/{id}/review",
                new { currentStatus = from, status = to, categoryId = 1, severity = "High" })).StatusCode);

    /// <summary>A Valhalla answer with a straight road past the hazard that Submit adds.</summary>
    public static string EastRoad(double latitude = 6.5244)
    {
        var shape = Line((latitude, 3.3), (latitude, 3.4), (latitude, 3.5));
        return JsonSerializer.Serialize(new
        {
            trip = new
            {
                summary = new { time = 1800.0, length = 22.1, has_toll = false, has_ferry = false },
                legs = new[]
                {
                    new
                    {
                        shape,
                        maneuvers = new object[] { new { type = 1, instruction = "Drive east.", length = 22.0, time = 1800.0 } }
                    }
                }
            }
        });
    }

    private static string Line(params (double Lat, double Lng)[] points)
    {
        var text = new System.Text.StringBuilder();
        int lastLat = 0, lastLng = 0;
        foreach (var (lat, lng) in points)
        {
            int nextLat = (int)Math.Round(lat * 1e6), nextLng = (int)Math.Round(lng * 1e6);
            Add(nextLat - lastLat);
            Add(nextLng - lastLng);
            (lastLat, lastLng) = (nextLat, nextLng);
        }

        return text.ToString();

        void Add(int change)
        {
            var value = change < 0 ? ~(change << 1) : change << 1;
            for (; value >= 32; value >>= 5)
            {
                text.Append((char)((32 | (value & 31)) + 63));
            }

            text.Append((char)(value + 63));
        }
    }

    public static object Trip(string name = "Work to Home", bool alerts = true) => new
    {
        name,
        from = new { name = "Work", latitude = 6.5244, longitude = 3.3 },
        to = new { name = "Home", latitude = 6.5244, longitude = 3.5 },
        mode = "Car",
        alerts
    };
}
