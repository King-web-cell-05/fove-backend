using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace fove_backend.Services.Push;

/// <summary>
/// The encryption that browsers ask for (RFC 8291). Google, Apple and the others
/// pass the message on, but cannot read it. A test compares this with the example
/// in the standard.
/// </summary>
public static class PushCrypto
{
    private const int RecordSize = 4096;

    public static byte[] Encrypt(byte[] message, string p256dh, string auth)
    {
        using var ours = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Encrypt(message, p256dh, auth, ours, RandomNumberGenerator.GetBytes(16));
    }

    public static byte[] Encrypt(
        byte[] message,
        string p256dh,
        string auth,
        ECDiffieHellman ours,
        byte[] salt)
    {
        var theirKey = Base64Url.DecodeFromChars(p256dh);
        var ourKey = PublicKey(ours.ExportParameters(false));

        using var theirs = ECDiffieHellman.Create(PublicParameters(theirKey));
        var shared = ours.DeriveRawSecretAgreement(theirs.PublicKey);

        var secret = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            shared,
            32,
            Base64Url.DecodeFromChars(auth),
            [.. "WebPush: info\0"u8, .. theirKey, .. ourKey]);
        var key = HKDF.DeriveKey(
            HashAlgorithmName.SHA256, secret, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(
            HashAlgorithmName.SHA256, secret, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());

        // 2 marks the last part of the message
        byte[] plain = [.. message, 2];
        if (plain.Length + 16 > RecordSize - 86)
        {
            throw new ArgumentException("The message is too long.", nameof(message));
        }

        var hidden = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, tag.Length))
        {
            aes.Encrypt(nonce, plain, hidden, tag);
        }

        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, RecordSize);
        return [.. salt, .. size, (byte)ourKey.Length, .. ourKey, .. hidden, .. tag];
    }

    /// <summary>True when a browser could really have made these keys.</summary>
    public static bool AreKeys(string p256dh, string auth)
    {
        try
        {
            using var key = ECDiffieHellman.Create(PublicParameters(Base64Url.DecodeFromChars(p256dh)));
            return Base64Url.DecodeFromChars(auth).Length == 16;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return false;
        }
    }

    public static byte[] PublicKey(ECParameters key) => [4, .. key.Q.X!, .. key.Q.Y!];

    private static ECParameters PublicParameters(byte[] key) =>
        key is [4, ..] && key.Length == 65
            ? new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = key[1..33], Y = key[33..] }
            }
            : throw new FormatException("This is not a P-256 key.");
}
