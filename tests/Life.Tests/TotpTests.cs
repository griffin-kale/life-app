using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Life.Web.Auth;

namespace Life.Tests;

[CollectionDefinition("totp")]
public sealed class TotpGroup : ICollectionFixture<AppFixture>;

/// <summary>Setup without passkey and sign-in with a code generator. Own database, because the setup needs an unclaimed one.</summary>
[Collection("totp")]
public sealed partial class TotpTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<code>([A-Z2-7 ]+)</code>")]
    private static partial Regex KeyPattern();

    private static async Task<HttpResponseMessage> FormAsync(HttpClient client, string page, string target, params (string Key, string Value)[] fields)
    {
        var html = await client.GetStringAsync(new Uri(page, UriKind.Relative));
        var token = TokenPattern().Match(html).Groups[1].Value;
        using var content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)), new("__RequestVerificationToken", token)]);
        using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = content };
        request.Headers.Add("Origin", "https://localhost");
        return await client.SendAsync(request);
    }

    private static byte[] FromBase32(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.Replace(" ", "", StringComparison.Ordinal))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }

        return [.. bytes];
    }

    [Fact]
    public void Codes_follow_RFC_6238()
    {
        var secret = Encoding.ASCII.GetBytes("12345678901234567890");
        Assert.Equal("287082", Totp.Code(secret, Totp.Step(DateTimeOffset.FromUnixTimeSeconds(59))));
        Assert.Equal("081804", Totp.Code(secret, Totp.Step(DateTimeOffset.FromUnixTimeSeconds(1111111109))));
        Assert.Equal("005924", Totp.Code(secret, Totp.Step(DateTimeOffset.FromUnixTimeSeconds(1234567890))));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.Base32(secret));
        Assert.Equal(secret, FromBase32(Totp.Base32(secret)));
        var now = DateTimeOffset.FromUnixTimeSeconds(1111111109);
        Assert.Equal(Totp.Step(now) - 1, Totp.Match(secret, Totp.Code(secret, Totp.Step(now) - 1), now));
        Assert.Null(Totp.Match(secret, Totp.Code(secret, Totp.Step(now) - 2), now));
        Assert.Null(Totp.Match(secret, "12345", now));
        var sealedSecret = Totp.Seal(secret, "server-secret-for-the-test-only-xxxxxxxx");
        Assert.DoesNotContain("1234567890", Encoding.ASCII.GetString(sealedSecret), StringComparison.Ordinal);
        Assert.Equal(secret, Totp.Open(sealedSecret, "server-secret-for-the-test-only-xxxxxxxx"));
        Assert.StartsWith("otpauth://totp/Life:Life?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=Life", Totp.Link(secret, "Life"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Setup_without_passkey_then_sign_in_with_the_code_generator()
    {
        using var phone = app.CreateClient();
        Assert.Contains("Ohne Passkey einrichten", await phone.GetStringAsync(new Uri("/setup", UriKind.Relative)), StringComparison.Ordinal);
        var refused = await FormAsync(phone, "/setup", "/setup?handler=Code", ("code", "falsch"), ("displayName", "Erfundene Person"));
        Assert.Contains("stimmen nicht", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var setup = await FormAsync(phone, "/setup", "/setup?handler=Code", ("code", app.EnrollmentCode), ("displayName", "Erfundene Person"));
        Assert.Equal("/authenticator", setup.Headers.Location?.OriginalString);
        var page = await phone.GetStringAsync(new Uri("/authenticator", UriKind.Relative));
        Assert.Contains("otpauth://totp/Life:Life?secret=", page, StringComparison.Ordinal);
        var secret = FromBase32(KeyPattern().Match(page).Groups[1].Value);

        // Before the first use the login page has no way in for a stranger with an old code.
        Assert.Contains("passt nicht", await (await FormAsync(phone, "/authenticator", "/authenticator", ("code", "000000"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var start = app.Clock.Now;
        try
        {
            var now = app.Clock.GetUtcNow();
            Assert.Equal(HttpStatusCode.Redirect, (await FormAsync(phone, "/authenticator", "/authenticator", ("code", Totp.Code(secret, Totp.Step(now))))).StatusCode);
            var after = await phone.GetStringAsync(new Uri("/authenticator", UriKind.Relative));
            Assert.Contains("ist eingerichtet", after, StringComparison.Ordinal);
            Assert.DoesNotContain("otpauth", after, StringComparison.Ordinal);

            // The same code does not work a second time, not even for signing in.
            using var laptop = app.CreateClient();
            Assert.Contains("passt nicht", await (await FormAsync(laptop, "/login", "/login?handler=Totp", ("code", Totp.Code(secret, Totp.Step(now))))).Content.ReadAsStringAsync(), StringComparison.Ordinal);

            app.Clock.Now = start.AddSeconds(Totp.StepSeconds);
            var signedIn = await FormAsync(laptop, "/login", "/login?handler=Totp", ("code", Totp.Code(secret, Totp.Step(app.Clock.GetUtcNow()))));
            Assert.Equal("/", signedIn.Headers.Location?.OriginalString);
            Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync(new Uri("/", UriKind.Relative))).StatusCode);

            // Five tries per address in 15 minutes: after that even the right code waits.
            app.Clock.Now = start.AddSeconds(Totp.StepSeconds * 2);
            using var guesser = app.CreateClient();
            for (var i = 0; i < 3; i++)
            {
                await FormAsync(guesser, "/login", "/login?handler=Totp", ("code", "000000"));
            }

            var right = await FormAsync(guesser, "/login", "/login?handler=Totp", ("code", Totp.Code(secret, Totp.Step(app.Clock.GetUtcNow()))));
            Assert.Equal(HttpStatusCode.OK, right.StatusCode);
            Assert.Contains("passt nicht", await right.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        finally
        {
            app.Clock.Now = start;
        }
    }
}
