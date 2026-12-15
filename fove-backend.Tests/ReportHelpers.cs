using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Models;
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
}
