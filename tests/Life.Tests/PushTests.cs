using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Life.Web.Push;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>Web Push: encryption after RFC 8291 against its own example, VAPID, the plan of what is due, devices and the page. Invented data only.</summary>
[Collection("app")]
public sealed partial class PushTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private const string Apple = "https://web.push.apple.com/QGuQyavXutnMH9Ab-erfunden";

    private static readonly string P256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";

    private static readonly string Auth = "BTBZMqHH6r4Tts7J_aSIgg";

    private PushRepository Push => app.Factory.Services.GetRequiredService<PushRepository>();

    private static byte[] B(string base64Url) => WebEncoders.Base64UrlDecode(base64Url);

    /// <summary>Berlin time of a day in the test clock's week, as UTC.</summary>
    private static DateTimeOffset Berlin(DateOnly day, int hour, int minute = 0)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    [Fact]
    public void Encryption_matches_the_example_of_RFC_8291()
    {
        var asPublic = B("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = B("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
            Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..] },
        });
        var body = PushRules.Encrypt(Encoding.ASCII.GetBytes("When I grow up, I want to be a watermelon"), B(P256dh), B(Auth), sender, B("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal(
            "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            WebEncoders.Base64UrlEncode(body));
    }

    [Fact]
    public void A_device_decrypts_what_Life_encrypts_and_each_message_differs()
    {
        using var device = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var p = device.ExportParameters(false);
        byte[] uaPublic = [0x04, .. p.Q.X!, .. p.Q.Y!];
        var auth = RandomNumberGenerator.GetBytes(16);
        var payload = PushRules.Payload(new PushMessage("Life", new string('ä', 300), "/coach", "warning"));
        var first = PushRules.Encrypt(payload, WebEncoders.Base64UrlEncode(uaPublic), WebEncoders.Base64UrlEncode(auth));
        var second = PushRules.Encrypt(payload, WebEncoders.Base64UrlEncode(uaPublic), WebEncoders.Base64UrlEncode(auth));
        Assert.NotEqual(first, second);

        // The receiving side of RFC 8291, written out here.
        var salt = first[..16];
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(16)));
        Assert.Equal(65, first[20]);
        var asPublic = first[21..86];
        using var senderKey = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..] } });
        var secret = device.DeriveRawSecretAgreement(senderKey.PublicKey);
        var ikm = HMACSHA256.HashData(HMACSHA256.HashData(auth, secret), (byte[])[.. "WebPush: info\0"u8.ToArray(), .. uaPublic, .. asPublic, 0x01]);
        var prk = HMACSHA256.HashData(salt, ikm);
        var cek = HMACSHA256.HashData(prk, (byte[])[.. "Content-Encoding: aes128gcm\0"u8.ToArray(), 0x01])[..16];
        var nonce = HMACSHA256.HashData(prk, (byte[])[.. "Content-Encoding: nonce\0"u8.ToArray(), 0x01])[..12];
        var cipher = first[86..^16];
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(cek, 16))
        {
            aes.Decrypt(nonce, cipher, first[^16..], plain);
        }

        Assert.Equal(0x02, plain[^1]);
        using var json = JsonDocument.Parse(plain.AsMemory(0, plain.Length - 1));
        Assert.Equal(PushRules.MaxBody, json.RootElement.GetProperty("body").GetString()!.Length);
        Assert.Equal("/coach", json.RootElement.GetProperty("url").GetString());
    }

    [Fact]
    public void Vapid_signs_for_the_push_service_with_the_key_from_the_file()
    {
        var scalar = PushRules.NewVapidKey();
        Assert.Matches("^[A-Za-z0-9_-]{43}$", scalar);
        using var key = PushRules.VapidKey(scalar);
        var header = PushRules.Vapid(key, Apple, "https://localhost", new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var match = Regex.Match(header, "^vapid t=([^.]+)\\.([^.]+)\\.([^,]+), k=(.+)$");
        Assert.True(match.Success);
        Assert.Equal(PushRules.PublicKey(key), match.Groups[4].Value);
        Assert.Equal(65, B(match.Groups[4].Value).Length);
        using var claims = JsonDocument.Parse(B(match.Groups[2].Value));
        Assert.Equal("https://web.push.apple.com", claims.RootElement.GetProperty("aud").GetString());
        Assert.Equal("https://localhost", claims.RootElement.GetProperty("sub").GetString());
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), claims.RootElement.GetProperty("exp").GetInt64());
        using var check = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = key.ExportParameters(false).Q });
        Assert.True(check.VerifyData(Encoding.ASCII.GetBytes(match.Groups[1].Value + "." + match.Groups[2].Value), B(match.Groups[3].Value), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.Throws<InvalidOperationException>(() => PushRules.VapidKey("AAAA"));
    }

    [Fact]
    public void Only_push_services_of_the_big_vendors_and_well_formed_keys_count()
    {
        Assert.NotNull(PushRules.Check(Apple, P256dh, Auth));
        Assert.NotNull(PushRules.Check("https://fcm.googleapis.com/fcm/send/abc", P256dh, Auth));
        Assert.NotNull(PushRules.Check("https://updates.push.services.mozilla.com/wpush/v2/abc", P256dh, Auth));
        foreach (var endpoint in new[]
        {
            "http://web.push.apple.com/x", "https://push.apple.com.evil.example/x", "https://evilpush.apple.com/x", "https://web.push.apple.com:8443/x",
            "https://user:pw@web.push.apple.com/x", "https://127.0.0.1/x", "web.push.apple.com/x", "https://web.push.apple.com/" + new string('a', 1000),
        })
        {
            Assert.Null(PushRules.Check(endpoint, P256dh, Auth));
        }

        Assert.Null(PushRules.Check(Apple, P256dh[..40], Auth));
        Assert.Null(PushRules.Check(Apple, "A" + P256dh[1..], Auth));
        Assert.Null(PushRules.Check(Apple, P256dh, Auth + "AAAA"));
        Assert.Null(PushRules.Check(Apple, P256dh, "kein base64!"));
        Assert.Equal(7 * 60 + 5, PushRules.Minutes("07:05"));
        Assert.Null(PushRules.Minutes("25:00"));
        Assert.Null(PushRules.Minutes("7 Uhr"));
    }

    [Fact]
    public void The_plan_sends_what_is_due_in_its_window_and_nothing_else()
    {
        var all = PushSettings.Default;
        string[] Keys(int now, bool monday = false, bool morningDone = false, bool eveningDone = false, bool weekStarted = false, int open = 0, int done = 0, string? warning = null, PushSettings? settings = null)
            => [.. PushRules.Plan(settings ?? all, now, monday, morningDone, eveningDone, weekStarted, open, done, warning).Select(p => p.Key)];

        Assert.Empty(Keys(6 * 60 + 59));
        Assert.Equal(["morning"], Keys(7 * 60));
        Assert.Equal(["morning"], Keys(9 * 60));
        Assert.Empty(Keys(9 * 60 + 1));
        Assert.Empty(Keys(7 * 60, morningDone: true));
        Assert.Equal(["morning", "warning"], Keys(7 * 60 + 5, warning: "Achtung"));
        Assert.Empty(Keys(21 * 60 + 1, warning: "Achtung", eveningDone: true));
        Assert.Equal(["afternoon"], Keys(15 * 60, open: 2));
        Assert.Empty(Keys(15 * 60, open: 2, done: 1));
        Assert.Empty(Keys(15 * 60, open: 0));
        Assert.Equal(["weekstart"], Keys(8 * 60 + 30, monday: true, morningDone: true));
        Assert.Empty(Keys(8 * 60 + 30, monday: true, morningDone: true, weekStarted: true));
        Assert.Equal(["evening"], Keys(20 * 60 + 30));
        Assert.Empty(Keys(20 * 60 + 30, settings: all with { Evening = false }));
        Assert.Equal(["morning"], Keys(23 * 60 + 50, settings: all with { MorningAt = 23 * 60 + 45 }));
    }

    [Fact]
    public async Task Devices_belong_to_one_person_and_a_round_sends_each_kind_once_a_day()
    {
        var (userId, _) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync("Andere Testperson");
        var endpoint = Apple + Guid.NewGuid().ToString("N");
        Assert.False(await Push.SubscribeAsync(userId, "https://evil.example/x", P256dh, Auth));
        Assert.True(await Push.SubscribeAsync(userId, endpoint, P256dh, Auth));
        Assert.True(await Push.SubscribeAsync(userId, endpoint, P256dh, Auth));
        Assert.False(await Push.SubscribeAsync(stranger, endpoint, P256dh, Auth));
        Assert.Equal(1, await Push.CountAsync(userId));
        Assert.Equal(0, await Push.CountAsync(stranger));
        Assert.False(await Push.UnsubscribeAsync(stranger, endpoint));
        Assert.Contains(userId, await Push.UsersAsync());
        Assert.DoesNotContain(stranger, await Push.UsersAsync());
        for (var i = 0; i < PushRules.MaxSubscriptions; i++)
        {
            await Push.SubscribeAsync(stranger, Apple + "limit" + i + Guid.NewGuid().ToString("N"), P256dh, Auth);
        }

        Assert.Equal(PushRules.MaxSubscriptions, await Push.CountAsync(stranger));
        Assert.False(await Push.SubscribeAsync(stranger, Apple + "one-too-many", P256dh, Auth));

        var start = app.Clock.Now;
        var today = app.Factory.Services.GetRequiredService<Life.Web.Security.BerlinClock>().Today;
        var day = today.AddDays(7 - (int)today.DayOfWeek + 2); // a Tuesday ahead
        try
        {
            app.Clock.Now = Berlin(day, 7, 10);
            app.Push.Result = _ => PushResult.Failed;
            Assert.Equal(0, await Push.TickAsync(userId));
            app.Push.Result = _ => PushResult.Sent;
            // "Ruhig" holds everything back, and nothing is marked as sent.
            var quiet = app.Factory.Services.GetRequiredService<Life.Web.Settings.QuietStore>();
            await quiet.SetAsync(userId, true);
            Assert.Equal(0, await Push.TickAsync(userId));
            await quiet.SetAsync(userId, false);
            Assert.Equal(1, await Push.TickAsync(userId));
            Assert.Equal(0, await Push.TickAsync(userId));
            var morning = app.Push.Sent.Last(s => s.Endpoint == endpoint);
            Assert.Equal(("Guten Morgen", "/morning"), (morning.Message.Title, morning.Message.Url));

            // Settings: the evening off, the morning later. An unknown device is removed when its service says gone.
            await Push.SaveSettingsAsync(userId, PushSettings.Default with { Evening = false, MorningAt = 9 * 60 });
            app.Clock.Now = Berlin(day, 20, 45);
            Assert.Equal(0, await Push.TickAsync(userId));
            app.Clock.Now = Berlin(day.AddDays(1), 9, 0);
            app.Push.Result = _ => PushResult.Gone;
            Assert.Equal(0, await Push.TickAsync(userId));
            Assert.Equal(0, await Push.CountAsync(userId));
            app.Push.Result = _ => PushResult.Sent;

            // Without a key on the server nothing goes out.
            Assert.True(await Push.SubscribeAsync(userId, endpoint, P256dh, Auth));
            app.Push.Available = false;
            Assert.Equal(0, await Push.TickAsync(userId));
        }
        finally
        {
            app.Push.Available = true;
            app.Push.Result = _ => PushResult.Sent;
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task The_page_saves_settings_as_a_form_and_the_device_joins_by_script()
    {
        var (userId, client) = await app.SignedInAsync();
        var page = await client.GetAsync(new Uri("/notifications", UriKind.Relative));
        var html = await page.Content.ReadAsStringAsync();
        var nonce = Regex.Match(page.Headers.GetValues("Content-Security-Policy").Single(), "'nonce-([^']+)'").Groups[1].Value;
        Assert.Contains("worker-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Matches("<script src=\"/js/push\\.js\\?v=[^\"]+\" nonce=\"" + Regex.Escape(nonce) + "\"></script>", html);
        Assert.Contains($"data-key=\"{app.Push.PublicKey}\"", html, StringComparison.Ordinal);
        Assert.Contains("Noch kein Gerät angemeldet.", html, StringComparison.Ordinal);
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(html).Groups[1].Value;

        async Task<HttpResponseMessage> Json(string path, string json, string origin = "https://localhost")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Add("Origin", origin);
            request.Headers.Add("RequestVerificationToken", token);
            return await client.SendAsync(request);
        }

        var endpoint = Apple + Guid.NewGuid().ToString("N");
        var subscription = JsonSerializer.Serialize(new { endpoint, keys = new { p256dh = P256dh, auth = Auth } });
        Assert.Equal(HttpStatusCode.BadRequest, (await Json("/push/subscribe", subscription, origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Json("/push/subscribe", JsonSerializer.Serialize(new { endpoint = "https://evil.example/x", keys = new { p256dh = P256dh, auth = Auth } }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Json("/push/subscribe", subscription)).StatusCode);
        Assert.Equal(1, await Push.CountAsync(userId));

        FormUrlEncodedContent Form(params (string, string)[] fields) => new([.. fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))]);
        Assert.Contains("Trag Uhrzeiten wie 07:00 ein.", await (await client.PostAsync(new Uri("/notifications?handler=Save", UriKind.Relative), Form(("morningAt", "7"), ("eveningAt", "20:30")))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(new Uri("/notifications?handler=Save", UriKind.Relative), Form(("kinds", "morning"), ("kinds", "weekstart"), ("kinds", "nonsense"), ("morningAt", "06:45"), ("eveningAt", "21:00")))).StatusCode);
        Assert.Equal(new PushSettings(true, false, false, false, true, 6 * 60 + 45, 21 * 60), await Push.SettingsAsync(userId));

        var test = await (await client.PostAsync(new Uri("/notifications?handler=Test", UriKind.Relative), Form())).Content.ReadAsStringAsync();
        Assert.Contains("Die Probe ist unterwegs.", test, StringComparison.Ordinal);
        Assert.Contains(app.Push.Sent, s => s.Endpoint == endpoint && s.Message.Tag == "test");
        Assert.Equal(HttpStatusCode.OK, (await Json("/push/unsubscribe", JsonSerializer.Serialize(new { endpoint }))).StatusCode);
        Assert.Equal(0, await Push.CountAsync(userId));

        // Service worker and manifest come from Life itself; Leben links the page.
        var anonymous = app.CreateClient();
        Assert.Contains("showNotification", await anonymous.GetStringAsync(new Uri("/sw.js", UriKind.Relative)), StringComparison.Ordinal);
        Assert.Contains("\"display\": \"standalone\"", await anonymous.GetStringAsync(new Uri("/manifest.webmanifest", UriKind.Relative)), StringComparison.Ordinal);
        Assert.Contains("href=\"/notifications\"", await client.GetStringAsync(new Uri("/settings", UriKind.Relative)), StringComparison.Ordinal);

        app.Push.Available = false;
        try
        {
            Assert.Contains("noch nicht eingerichtet", await client.GetStringAsync(new Uri("/notifications", UriKind.Relative)), StringComparison.Ordinal);
        }
        finally
        {
            app.Push.Available = true;
        }
    }
}
