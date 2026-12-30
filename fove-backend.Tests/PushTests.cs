using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using fove_backend.Services;
using fove_backend.Services.Push;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

/// <summary>Has its own keys and reads alerts, as a real phone does.</summary>
public sealed class TestPhone : IDisposable
{
    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _auth = RandomNumberGenerator.GetBytes(16);

    public string Endpoint { get; } = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";

    private byte[] PublicKey => PushCrypto.PublicKey(_key.ExportParameters(false));

    public Task<HttpResponseMessage> SwitchOn(HttpClient client, string? endpoint = null) =>
        client.PostAsJsonAsync("/api/push/devices", new
        {
            endpoint = endpoint ?? Endpoint,
            p256dh = Base64Url.EncodeToString(PublicKey),
            auth = Base64Url.EncodeToString(_auth)
        });

    public JsonElement Read(byte[] body)
    {
        var salt = body[..16];
        var serverKey = body[21..86];
        using var server = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = serverKey[1..33], Y = serverKey[33..] }
        });
        var secret = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            _key.DeriveRawSecretAgreement(server.PublicKey),
            32,
            _auth,
            [.. "WebPush: info\0"u8, .. PublicKey, .. serverKey]);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());
        var plain = new byte[body.Length - 86 - 16];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, body[86..^16], body[^16..], plain);
        return JsonSerializer.Deserialize<JsonElement>(plain.AsSpan(0, plain.Length - 1));
    }

    public void Dispose() => _key.Dispose();
}

public sealed class PushTests : IDisposable
{
    private readonly FoveApiFactory _api = new();
    private readonly TestPhone _phone = new();

    public PushTests()
    {
        _api.Routes.Says(EastRoad());
        _api.Push.Respond = () => new HttpResponseMessage(HttpStatusCode.Created);
    }

    public void Dispose()
    {
        _phone.Dispose();
        _api.Dispose();
    }

    private async Task<HttpClient> Driver(bool alerts = true)
    {
        var driver = await _api.SignedIn("driver@example.com");
        await driver.PostAsJsonAsync("/api/saved/trips", Trip(alerts: alerts));
        await _phone.SwitchOn(driver);
        return driver;
    }

    /// <summary>Does the background work that the test queue only wrote down.</summary>
    private async Task Work()
    {
        foreach (var news in _api.News.Added.ToList())
        {
            using var scope = _api.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<HazardNewsService>()
                .HandleAsync(news, CancellationToken.None);
        }

        _api.News.Added.Clear();
    }

    private Task<Guid> HazardId() => _api.QueryAsync(db => db.Hazards.Select(h => h.Id).SingleAsync());

    /// <summary>The example in RFC 8291, section 5.</summary>
    [Fact]
    public void Encryption_matches_the_standard()
    {
        static byte[] Bytes(string text) => Base64Url.DecodeFromChars(text);
        var ourKey = Bytes("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var ours = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Bytes("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
            Q = new ECPoint { X = ourKey[1..33], Y = ourKey[33..] }
        });

        var hidden = PushCrypto.Encrypt(
            Encoding.UTF8.GetBytes("When I grow up, I want to be a watermelon"),
            "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4",
            "BTBZMqHH6r4Tts7J_aSIgg",
            ours,
            Bytes("DGv6ra1nlYgDCS1FRnbzlw"));

        Assert.Equal(
            "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            Base64Url.EncodeToString(hidden));
    }

    [Fact]
    public async Task The_signature_can_be_checked_with_the_public_key()
    {
        var driver = await Driver();
        await driver.PostAsJsonAsync("/api/push/test", new { endpoint = _phone.Endpoint });
        Assert.Equal("FOVE alerts work", _phone.Read(_api.Push.Bodies.Single()).GetProperty("title").GetString());

        var keys = _api.Services.GetRequiredService<PushKeys>();
        var parts = keys.Authorization(new Uri(_phone.Endpoint))["vapid t=".Length..].Split(", k=");
        var token = parts[0].Split('.');
        var key = Base64Url.DecodeFromChars(parts[1]);
        using var check = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = key[1..33], Y = key[33..] }
        });
        Assert.True(check.VerifyData(
            Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"),
            Base64Url.DecodeFromChars(token[2]),
            HashAlgorithmName.SHA256));
        Assert.Contains(
            "\"aud\":\"https://fcm.googleapis.com\"",
            Encoding.UTF8.GetString(Base64Url.DecodeFromChars(token[1])));
    }

    [Theory]
    [InlineData("https://evil.example/send")]
    [InlineData("http://fcm.googleapis.com/send")]
    [InlineData("https://fcm.googleapis.com.evil.example/send")]
    [InlineData("https://fcm.googleapis.com:8443/send")]
    [InlineData("https://evilpush.apple.com.example/send")]
    [InlineData("http://localhost:5432/")]
    public async Task Our_server_only_calls_real_push_services(string endpoint)
    {
        var client = await _api.SignedIn();
        Assert.Equal(HttpStatusCode.BadRequest, (await _phone.SwitchOn(client, endpoint)).StatusCode);
        Assert.Equal(0, await _api.QueryAsync(db => db.PushDevices.CountAsync()));
    }

    [Fact]
    public async Task One_unchecked_report_alarms_nobody_until_an_admin_verifies_it()
    {
        await Driver();
        await Submit(await _api.SignedIn());
        await Work();
        Assert.Empty(_api.Push.Bodies);

        await Review(await _api.SignedInAdmin(), await HazardId(), "Submitted", "Verified");
        await Work();

        var alert = _phone.Read(Assert.Single(_api.Push.Bodies));
        Assert.Equal("Pothole on your route", alert.GetProperty("title").GetString());
        Assert.Equal(
            "Work to Home: high severity on Ikorodu Road. Verified by FOVE.",
            alert.GetProperty("body").GetString());
        Assert.Equal("/map#6.524400,3.379200", alert.GetProperty("url").GetString());
    }

    [Fact]
    public async Task Two_people_are_enough_and_everyone_hears_it_once()
    {
        await Driver();
        await Submit(await _api.SignedIn());
        var again = Valid();
        again["hazardId"] = await HazardId();
        await (await _api.SignedIn("bola@example.com")).PostAsJsonAsync("/api/reports", again);
        await Work();

        // The road name is a stranger's own text, so it is left out until it is checked
        Assert.Equal(
            "Work to Home: high severity. Reported, not verified yet.",
            _phone.Read(Assert.Single(_api.Push.Bodies)).GetProperty("body").GetString());

        await Review(await _api.SignedInAdmin(), await HazardId(), "Submitted", "Verified");
        await Work();
        Assert.Single(_api.Push.Bodies);
    }

    [Theory]
    [InlineData("alerts off")]
    [InlineData("other road")]
    [InlineData("own report")]
    [InlineData("suspended")]
    [InlineData("low severity")]
    public async Task Nobody_is_alerted_without_a_reason(string reason)
    {
        if (reason == "other road")
        {
            _api.Routes.Says(EastRoad(6.55));
        }

        var driver = await Driver(alerts: reason != "alerts off");
        var report = Valid();
        report["severity"] = reason == "low severity" ? "Low" : "High";
        var reporter = reason == "own report" ? driver : await _api.SignedIn();
        await reporter.PostAsJsonAsync("/api/reports", report);
        if (reason == "suspended")
        {
            await _api.QueryAsync(db => db.Users
                .Where(user => user.Email == "driver@example.com")
                .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsSuspended, true)));
        }

        var admin = await _api.SignedInAdmin();
        await admin.PostAsJsonAsync(
            $"/api/admin/hazards/{await HazardId()}/review",
            new { currentStatus = "Submitted", status = "Verified", categoryId = 1, severity = report["severity"] });
        await Work();

        Assert.Empty(_api.Push.Bodies);
    }

    [Fact]
    public async Task A_device_that_switched_off_is_forgotten()
    {
        var driver = await Driver();
        _api.Push.Respond = () => new HttpResponseMessage(HttpStatusCode.Gone);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await driver.PostAsJsonAsync("/api/push/test", new { endpoint = _phone.Endpoint })).StatusCode);
        Assert.Equal(0, await _api.QueryAsync(db => db.PushDevices.CountAsync()));
    }

    [Fact]
    public async Task A_short_outage_or_a_dead_device_does_not_lose_the_alert()
    {
        var driver = await Driver();
        using var tablet = new TestPhone();
        await tablet.SwitchOn(driver);
        await Submit(await _api.SignedIn());
        await Review(await _api.SignedInAdmin(), await HazardId(), "Submitted", "Verified");

        // The first device is gone, the second one fails once and then works
        var answers = new Queue<HttpStatusCode>(
            [HttpStatusCode.Gone, HttpStatusCode.ServiceUnavailable, HttpStatusCode.Created]);
        _api.Push.Respond = () => new HttpResponseMessage(answers.Dequeue());
        await Work();

        Assert.Empty(answers);
        Assert.Equal(3, _api.Push.Bodies.Count);
        Assert.Equal(1, await _api.QueryAsync(db => db.PushDevices.CountAsync()));
    }

    [Fact]
    public async Task A_shared_device_belongs_to_the_last_person()
    {
        var driver = await Driver();
        var bola = await _api.SignedIn("bola@example.com");
        Assert.Equal(HttpStatusCode.NoContent, (await _phone.SwitchOn(bola)).StatusCode);

        var test = new { endpoint = _phone.Endpoint };
        Assert.Equal(HttpStatusCode.NotFound, (await driver.PostAsJsonAsync("/api/push/test", test)).StatusCode);
        await driver.PostAsJsonAsync("/api/push/devices/remove", test);
        Assert.Equal(1, await _api.QueryAsync(db => db.PushDevices.CountAsync()));
        await bola.PostAsJsonAsync("/api/push/devices/remove", test);
        Assert.Equal(0, await _api.QueryAsync(db => db.PushDevices.CountAsync()));
    }

    [Fact]
    public async Task The_state_is_filled_in_later()
    {
        _api.Places.Says("""{"features":[{"properties":{"state":"Lagos State","countrycode":"NG"},"geometry":{"coordinates":[3.3,6.5]}}]}""");
        await Submit(await _api.SignedIn());
        await Work();
        Assert.Equal("Lagos", await _api.QueryAsync(db => db.Hazards.Select(h => h.State).SingleAsync()));
    }
}
