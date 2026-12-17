using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using fove_backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SkiaSharp;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public class HostingTests
{
    private const string Key = "a-secret-only-the-website-knows=";

    private static FoveApiFactory BehindWebsite(int limit = 1000) => new()
    {
        AuthRequestsPerMinute = limit,
        Settings = new() { [WebsiteOnly.KeySetting] = Key }
    };

    private static async Task<HttpStatusCode> Ask(
        HttpClient client,
        string? key,
        string visitor = "1.1.1.1")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/resend-verification")
        {
            Content = JsonContent.Create(new { email = "nobody@example.com" })
        };
        if (key is not null)
        {
            request.Headers.Add(WebsiteOnly.KeyHeader, key);
        }

        request.Headers.Add(WebsiteOnly.VisitorHeader, visitor);
        request.Headers.Add("X-Forwarded-For", Guid.NewGuid().ToString());
        return (await client.SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task Only_the_website_can_use_the_api_when_there_is_a_key()
    {
        using var api = BehindWebsite();
        var client = api.HttpsClient();

        Assert.Equal(HttpStatusCode.Forbidden, await Ask(client, null));
        Assert.Equal(HttpStatusCode.Forbidden, await Ask(client, "wrong"));
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await client.GetAsync("/api/reports/categories")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, await Ask(client, Key));

        // The host checks this without a key
        Assert.Equal("OK", await client.GetStringAsync("/health"));
    }

    [Fact]
    public async Task Every_visitor_has_their_own_sign_in_limit()
    {
        using var api = BehindWebsite(limit: 2);
        var client = api.HttpsClient();

        await Ask(client, Key);
        await Ask(client, Key);
        Assert.Equal(HttpStatusCode.TooManyRequests, await Ask(client, Key));
        Assert.Equal(HttpStatusCode.Accepted, await Ask(client, Key, "2.2.2.2"));
    }

    [Fact]
    public async Task Login_keys_are_kept_in_the_database()
    {
        using var api = new FoveApiFactory();
        await api.SignedIn();

        Assert.NotEmpty(await api.QueryAsync(db => db.DataProtectionKeys.ToListAsync()));
    }

    [Fact]
    public async Task Photos_go_to_the_private_bucket_and_come_back()
    {
        var bucket = new FakeBucket();
        using var api = WithBucket(bucket);
        var client = await api.SignedIn();
        var reportId = (await Submit(client)).GetProperty("id").GetString();

        var upload = await client.PostAsync($"/api/reports/{reportId}/photos", Photo());
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        var photoId = (await upload.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString();

        var stored = Assert.Single(bucket.Files);
        Assert.StartsWith("report-photos/", stored.Key);
        Assert.Equal(
            stored.Value,
            await client.GetByteArrayAsync($"/api/reports/{reportId}/photos/{photoId}"));
        Assert.All(bucket.Keys, key => Assert.Equal("storage-secret", key));

        // Someone else still gets nothing
        var other = await api.SignedIn("bola@example.com");
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await other.GetAsync($"/api/reports/{reportId}/photos/{photoId}")).StatusCode);

        bucket.Files.Clear();
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/reports/{reportId}/photos/{photoId}")).StatusCode);
    }

    [Fact]
    public async Task A_photo_that_was_not_stored_is_not_listed()
    {
        using var api = WithBucket(new FakeBucket { Broken = true });
        var client = await api.SignedIn();
        var reportId = (await Submit(client)).GetProperty("id").GetString();

        var upload = await client.PostAsync($"/api/reports/{reportId}/photos", Photo());

        Assert.Equal(HttpStatusCode.InternalServerError, upload.StatusCode);
        Assert.Equal(0, await api.QueryAsync(db => db.ReportPhotos.CountAsync()));
    }

    [Fact]
    public void Online_database_connections_are_encrypted_and_few()
    {
        var settings = new NpgsqlConnectionStringBuilder(
            OnlineSetup.ConnectionString("Host=db.example;Username=a;Password=b"));
        Assert.Equal(SslMode.Require, settings.SslMode);
        Assert.Equal(7, settings.MaxPoolSize);

        settings = new NpgsqlConnectionStringBuilder(
            OnlineSetup.ConnectionString("Host=db.example;SSL Mode=VerifyFull;Maximum Pool Size=3"));
        Assert.Equal(SslMode.VerifyFull, settings.SslMode);
        Assert.Equal(3, settings.MaxPoolSize);
    }

    [Fact]
    public void A_server_without_its_settings_does_not_start()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            OnlineSetup.CheckSettings(new ConfigurationBuilder().Build()));

        Assert.Contains(WebsiteOnly.KeySetting, error.Message);
        Assert.Contains("PhotoStorage:SupabaseUrl", error.Message);
    }

    private static FoveApiFactory WithBucket(FakeBucket bucket) => new()
    {
        PhotoServer = bucket,
        Settings = new()
        {
            ["PhotoStorage:SupabaseUrl"] = "https://storage.example",
            ["PhotoStorage:SupabaseKey"] = "storage-secret"
        }
    };

    private static ByteArrayContent Photo()
    {
        using var bitmap = new SKBitmap(40, 30);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        var content = new ByteArrayContent(data.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return content;
    }

    /// <summary>Answers like Supabase Storage.</summary>
    private class FakeBucket : HttpMessageHandler
    {
        private const string Root = "/storage/v1/object/";

        public Dictionary<string, byte[]> Files { get; } = [];

        public List<string> Keys { get; } = [];

        public bool Broken { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Keys.Add(request.Headers.GetValues("apikey").Single());
            if (Broken)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            var path = request.RequestUri!.AbsolutePath;
            Assert.StartsWith(Root, path);
            path = path[Root.Length..];

            if (request.Method == HttpMethod.Post)
            {
                Files.Add(path, await request.Content!.ReadAsByteArrayAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.StartsWith("authenticated/", path);
            return Files.TryGetValue(path["authenticated/".Length..], out var file)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) }
                : new HttpResponseMessage(HttpStatusCode.BadRequest);
        }
    }
}
