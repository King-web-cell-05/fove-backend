using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using fove_backend.Configuration;
using Microsoft.Extensions.Options;

namespace fove_backend.Services.Push;

/// <summary>
/// Proves to Google, Apple and the others that a message comes from FOVE (RFC 8292).
/// The key is worked out from the secret the server already has, so there is nothing
/// extra to set up. If that secret changes, devices sign up again by themselves.
/// </summary>
public sealed class PushKeys : IDisposable
{
    private readonly ECDsa _key;
    private readonly string _contact;
    private readonly TimeProvider _clock;

    public PushKeys(
        IOptions<EmailVerificationOptions> options,
        IConfiguration configuration,
        TimeProvider clock)
    {
        _key = Derive(options.Value.HashKey);
        _contact = configuration["Push:Contact"] ?? "https://foveroadsense.vercel.app";
        _clock = clock;
        PublicKey = Base64Url.EncodeToString(PushCrypto.PublicKey(_key.ExportParameters(false)));
    }

    /// <summary>Not a secret. Browsers need it to switch on alerts.</summary>
    public string PublicKey { get; }

    public string Authorization(Uri endpoint)
    {
        var claims = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["aud"] = endpoint.GetLeftPart(UriPartial.Authority),
            ["exp"] = _clock.GetUtcNow().AddHours(12).ToUnixTimeSeconds(),
            ["sub"] = _contact
        });
        var text = Encode("{\"typ\":\"JWT\",\"alg\":\"ES256\"}") + "." + Encode(claims);
        var signature = _key.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256);
        return $"vapid t={text}.{Base64Url.EncodeToString(signature)}, k={PublicKey}";
    }

    public void Dispose() => _key.Dispose();

    private static string Encode(string text) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));

    private static ECDsa Derive(string secret)
    {
        // Almost every number is a valid key. The loop covers the few that are not.
        for (var attempt = 0; ; attempt++)
        {
            var number = HKDF.DeriveKey(
                HashAlgorithmName.SHA256,
                Encoding.UTF8.GetBytes(secret),
                32,
                info: Encoding.UTF8.GetBytes($"fove push key {attempt}"));
            try
            {
                return ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    D = number
                });
            }
            catch (CryptographicException) when (attempt < 5)
            {
            }
        }
    }
}
