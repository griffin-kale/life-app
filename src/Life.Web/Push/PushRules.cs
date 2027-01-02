using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Life.Web.Push;

/// <summary>A device's subscription as the browser hands it over.</summary>
public sealed record PushSubscription(string Endpoint, string P256dh, string Auth);

/// <summary>Which notifications a person wants and when. Times are minutes after midnight in Berlin.</summary>
public sealed record PushSettings(bool Morning, bool Evening, bool Warning, bool Afternoon, bool WeekStart, int MorningAt, int EveningAt, bool Sport = true, int SportAt = 12 * 60 + 30)
{
    public static PushSettings Default { get; } = new(true, true, true, true, true, 7 * 60, 20 * 60 + 30);
}

/// <summary>What goes to a device: title, text, the page a tap opens and a tag that replaces an older one of the same kind.</summary>
public sealed record PushMessage(string Title, string Body, string Url, string Tag);

/// <summary>
/// Web Push without a package (Life 0.40 used web-push). The content is encrypted end to end after RFC 8291 (aes128gcm),
/// the push service sees only ciphertext. The server signs each request with VAPID (RFC 8292, ES256).
/// Pure, without a database, so tests check it against the example of RFC 8291.
/// </summary>
public static class PushRules
{
    /// <summary>Only the push services of the big vendors. Keeps anyone from using Life as a springboard to arbitrary addresses.</summary>
    private static readonly string[] Hosts = ["push.apple.com", "fcm.googleapis.com", "push.services.mozilla.com", "notify.windows.com"];

    public const int RecordSize = 4096;
    public const int MaxBody = 240;
    public const int LateMinutes = 120;
    public const int AfternoonAt = 15 * 60;
    public const int WeekStartAt = 8 * 60 + 30;
    public const int WarningUntil = 21 * 60;
    public const int MaxSubscriptions = 10;

    private static readonly byte[] KeyInfo = Encoding.ASCII.GetBytes("WebPush: info\0");
    private static readonly byte[] CekInfo = Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0");
    private static readonly byte[] NonceInfo = Encoding.ASCII.GetBytes("Content-Encoding: nonce\0");

    public static bool EndpointOk(string? endpoint)
        => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && endpoint!.Length <= 1000
            && string.IsNullOrEmpty(uri.UserInfo) && Hosts.Any(h => uri.Host == h || uri.Host.EndsWith("." + h, StringComparison.Ordinal));

    /// <summary>A subscription Life keeps: known endpoint, a P-256 point of 65 bytes, an auth secret of 16 bytes.</summary>
    public static PushSubscription? Check(string? endpoint, string? p256dh, string? auth)
    {
        if (!EndpointOk(endpoint) || Decode(p256dh) is not { Length: 65 } point || point[0] != 0x04 || Decode(auth) is not { Length: 16 })
        {
            return null;
        }

        return new PushSubscription(endpoint!, p256dh!, auth!);
    }

    private static byte[]? Decode(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 200)
        {
            return null;
        }

        try
        {
            return WebEncoders.Base64UrlDecode(value.TrimEnd('='));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>"07:00" to minutes; null when it is no time of day.</summary>
    public static int? Minutes(string? time)
        => TimeOnly.TryParseExact(time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t) ? t.Hour * 60 + t.Minute : null;

    public static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// <summary>Due when the time is reached and at most two hours ago. A server that was down catches up, a late morning does not wake anyone at noon.</summary>
    public static bool Due(int now, int at) => now - at is >= 0 and <= LateMinutes;

    /// <summary>What is due now, in a fixed order. Each kind goes at most once a day; the caller claims it before sending.</summary>
    public static IReadOnlyList<(string Key, PushMessage Message)> Plan(PushSettings settings, int now, bool monday, bool morningDone, bool eveningDone, bool weekStarted, int todayOpen, int todayDone, string? warning)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var plan = new List<(string, PushMessage)>();
        if (settings.Morning && !morningDone && Due(now, settings.MorningAt))
        {
            plan.Add(("morning", new PushMessage("Guten Morgen", "Zwei Minuten für den Tag: wie erholt du bist und was zuerst kommt.", "/morning", "morning")));
        }

        if (settings.Evening && !eveningDone && Due(now, settings.EveningAt))
        {
            plan.Add(("evening", new PushMessage("Abschluss", "Zwei Minuten: Offenes verteilen, dann ist der Tag zu.", "/evening", "evening")));
        }

        if (settings.Warning && warning is not null && now >= settings.MorningAt + 5 && now <= WarningUntil)
        {
            plan.Add(("warning", new PushMessage("Achtung", warning.Length > MaxBody ? warning[..MaxBody] : warning, "/coach", "warning")));
        }

        if (settings.Afternoon && todayOpen > 0 && todayDone == 0 && Due(now, AfternoonAt))
        {
            plan.Add(("afternoon", new PushMessage("Nachmittag", "Von Heute ist noch nichts erledigt. Nimm die erste Sache, dreißig Minuten reichen.", "/", "afternoon")));
        }

        if (settings.WeekStart && monday && !weekStarted && Due(now, WeekStartAt))
        {
            plan.Add(("weekstart", new PushMessage("Wochenstart", "Zehn Minuten für die Woche: Rückblick, Engpass, Wochenziel.", "/week", "weekstart")));
        }

        return plan;
    }

    /// <summary>
    /// With "Ruhig" on: at most three a day, one each in the morning, at noon and in the evening (Peter, 26.12.2026).
    /// The morning says what "Wir" says: weather, clothes, appointments. Without it, how many things are open.
    /// </summary>
    public static IReadOnlyList<(string Key, PushMessage Message)> CorePlan(PushSettings settings, DateOnly today, int now, Life.Web.Core.CoreFacts facts, int open, string? together = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(facts);
        var plan = new List<(string, PushMessage)>();
        if (settings.Morning && Due(now, settings.MorningAt))
        {
            var things = open switch { 0 => "Welche drei Dinge schaffst du bis zur Mittagspause?", 1 => "Ein Ding bis zur Mittagspause.", 2 => "Zwei Dinge bis zur Mittagspause.", _ => "Drei Dinge bis zur Mittagspause." };
            plan.Add(("morning", new PushMessage("Heute", together ?? things, "/", "morning")));
        }

        if (settings.Sport && Life.Web.Core.CoreRules.IsSportDay(today) && !facts.SportDone && Due(now, settings.SportAt))
        {
            plan.Add(("sport", new PushMessage("Sport", "20 Minuten, zu Hause.", "/sport", "sport")));
        }

        if (settings.Evening && !facts.Closed && Due(now, settings.EveningAt))
        {
            plan.Add(("evening", new PushMessage("Abendroutine", "13 Minuten, dann ist der Tag zu.", "/routine", "evening")));
        }

        return plan;
    }

    /// <summary>The JSON the service worker reads. Text is cut to fit a lock screen.</summary>
    public static byte[] Payload(PushMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return JsonSerializer.SerializeToUtf8Bytes(new { title = message.Title, body = message.Body.Length > MaxBody ? message.Body[..MaxBody] : message.Body, url = message.Url, tag = message.Tag });
    }

    /// <summary>
    /// RFC 8291: encrypts for one device. A fresh key pair and salt per message. The body is one record:
    /// salt, record size, the sender's public key, then the ciphertext of the payload with the delimiter 0x02.
    /// </summary>
    public static byte[] Encrypt(byte[] plaintext, string uaPublic, string authSecret)
    {
        using var sender = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Encrypt(plaintext, WebEncoders.Base64UrlDecode(uaPublic), WebEncoders.Base64UrlDecode(authSecret), sender, RandomNumberGenerator.GetBytes(16));
    }

    /// <summary>With a given key pair and salt, for the test against the RFC's example.</summary>
    internal static byte[] Encrypt(byte[] plaintext, byte[] uaPublic, byte[] authSecret, ECDiffieHellman sender, byte[] salt)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentNullException.ThrowIfNull(uaPublic);
        ArgumentNullException.ThrowIfNull(sender);
        using var receiver = ECDiffieHellman.Create(PublicParameters(uaPublic));
        var asPublic = Point(sender.ExportParameters(false));
        var ecdhSecret = sender.DeriveRawSecretAgreement(receiver.PublicKey);
        var prkKey = HMACSHA256.HashData(authSecret, ecdhSecret);
        byte[] keyInfo = [.. KeyInfo, .. uaPublic, .. asPublic, 0x01];
        var ikm = HMACSHA256.HashData(prkKey, keyInfo);
        var prk = HMACSHA256.HashData(salt, ikm);
        byte[] cekInfo = [.. CekInfo, 0x01];
        byte[] nonceInfo = [.. NonceInfo, 0x01];
        var cek = HMACSHA256.HashData(prk, cekInfo)[..16];
        var nonce = HMACSHA256.HashData(prk, nonceInfo)[..12];

        byte[] padded = [.. plaintext, 0x02];
        var ciphertext = new byte[padded.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(cek, 16))
        {
            aes.Encrypt(nonce, padded, ciphertext, tag);
        }

        var header = new byte[16 + 4 + 1];
        salt.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), RecordSize);
        header[20] = (byte)asPublic.Length;
        CryptographicOperations.ZeroMemory(ecdhSecret);
        CryptographicOperations.ZeroMemory(cek);
        return [.. header, .. asPublic, .. ciphertext, .. tag];
    }

    /// <summary>The VAPID header for one push service: a JWT signed with ES256 for twelve hours, and the public key.</summary>
    public static string Vapid(ECDsa key, string endpoint, string subject, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);
        var audience = new Uri(endpoint).GetLeftPart(UriPartial.Authority);
        var header = WebEncoders.Base64UrlEncode("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"u8.ToArray());
        var claims = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new { aud = audience, exp = now.AddHours(12).ToUnixTimeSeconds(), sub = subject }));
        var signature = key.SignData(Encoding.ASCII.GetBytes(header + "." + claims), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={header}.{claims}.{WebEncoders.Base64UrlEncode(signature)}, k={PublicKey(key)}";
    }

    /// <summary>The public key as the browser wants it for subscribing: the uncompressed point, base64url.</summary>
    public static string PublicKey(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return WebEncoders.Base64UrlEncode(Point(key.ExportParameters(false)));
    }

    /// <summary>The VAPID key from its secret file: the private scalar, 32 bytes, base64url.</summary>
    public static ECDsa VapidKey(string privateScalar)
    {
        var d = WebEncoders.Base64UrlDecode(privateScalar.Trim());
        if (d.Length != 32)
        {
            throw new InvalidOperationException("Setting has the wrong form: vapid_private_key");
        }

        return ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = d });
    }

    /// <summary>A new VAPID key for the secret file, made on the server.</summary>
    public static string NewVapidKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return WebEncoders.Base64UrlEncode(key.ExportParameters(true).D!);
    }

    private static byte[] Point(ECParameters parameters) => [0x04, .. parameters.Q.X!, .. parameters.Q.Y!];

    private static ECParameters PublicParameters(byte[] point)
        => point is { Length: 65 } && point[0] == 0x04
            ? new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..] } }
            : throw new CryptographicException("Not a P-256 point.");
}
