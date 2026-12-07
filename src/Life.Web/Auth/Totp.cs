using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Life.Web.Auth;

/// <summary>Time-based one-time codes after RFC 6238 (HMAC-SHA1, 30 seconds, 6 digits), as Apple Passwords and every authenticator app read them.</summary>
public static class Totp
{
    public const int StepSeconds = 30;
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    public static long Step(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        // RFC 6238 and every authenticator app use HMAC-SHA1. As an HMAC it is not weakened by SHA-1 collisions.
#pragma warning disable CA5350
        var hash = HMACSHA1.HashData(secret, counter);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0f;
        var value = (BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset, 4)) & 0x7fffffff) % 1_000_000;
        return value.ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>The step a code belongs to, one step of clock drift either way allowed. Null when it fits none.</summary>
    public static long? Match(byte[] secret, string? code, DateTimeOffset now)
    {
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        var current = Step(now);
        long? found = null;
        foreach (var step in new[] { current - 1, current, current + 1 })
        {
            // Compare all three in constant time, so timing does not tell which step matched.
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(code)))
            {
                found = step;
            }
        }

        return found;
    }

    public static string Base32(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var output = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                output.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            output.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return output.ToString();
    }

    /// <summary>The link that opens Apple Passwords (or another authenticator app) to add the code generator.</summary>
    public static string Link(byte[] secret, string account) =>
        $"otpauth://totp/Life:{Uri.EscapeDataString(account)}?secret={Base32(secret)}&issuer=Life&algorithm=SHA1&digits=6&period={StepSeconds}";

    /// <summary>The secret at rest: AES-GCM with a key derived from the enrolment code, which never leaves the server.</summary>
    public static byte[] Seal(byte[] secret, string serverSecret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[secret.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(Key(serverSecret), 16);
        aes.Encrypt(nonce, secret, cipher, tag);
        return [.. nonce, .. cipher, .. tag];
    }

    public static byte[] Open(byte[] sealedSecret, string serverSecret)
    {
        ArgumentNullException.ThrowIfNull(sealedSecret);
        var secret = new byte[sealedSecret.Length - 28];
        using var aes = new AesGcm(Key(serverSecret), 16);
        aes.Decrypt(sealedSecret.AsSpan(0, 12), sealedSecret.AsSpan(12, secret.Length), sealedSecret.AsSpan(12 + secret.Length), secret);
        return secret;
    }

    private static byte[] Key(string serverSecret) => HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(serverSecret), 32, info: "life-totp"u8.ToArray());
}
