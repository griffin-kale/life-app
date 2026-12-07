using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Life.Web.Auth;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>Own database, because enrolling the first person can happen only once.</summary>
[Collection("passkeys")]
public sealed partial class PasskeyTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private sealed class Browser(HttpClient client)
    {
        private readonly Dictionary<string, string> cookies = [];
        private string csrf = "";

        /// <summary>A second browser that stole every cookie and the CSRF token of this one.</summary>
        public Browser Clone()
        {
            var copy = new Browser(client) { csrf = csrf };
            foreach (var cookie in cookies)
            {
                copy.cookies[cookie.Key] = cookie.Value;
            }

            return copy;
        }

        public async Task<HttpResponseMessage> GetAsync(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            return await SendAsync(request);
        }

        public async Task OpenAsync(string path)
        {
            var response = await GetAsync(path);
            csrf = TokenPattern().Match(await response.Content.ReadAsStringAsync()).Groups[1].Value;
        }

        public Task<HttpResponseMessage> PostJsonAsync(string path, string json, string origin = "https://localhost", bool withCsrf = true, string contentType = "application/json")
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, contentType) };
            request.Headers.Add("Origin", origin);
            if (withCsrf)
            {
                request.Headers.Add("RequestVerificationToken", csrf);
            }

            return SendAsync(request);
        }

        public Task<HttpResponseMessage> PostFormAsync(string path)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = csrf }) };
            return SendAsync(request);
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
        {
            if (cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => $"{c.Key}={c.Value}")));
            }

            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var setCookie in setCookies)
                {
                    var pair = setCookie.Split(';')[0].Split('=', 2);
                    if (pair[1].Length == 0 || setCookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                    {
                        cookies.Remove(pair[0]);
                    }
                    else
                    {
                        cookies[pair[0]] = pair[1];
                    }

                    Assert.StartsWith("__Host-", pair[0], StringComparison.Ordinal);
                    Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("domain=", setCookie, StringComparison.OrdinalIgnoreCase);
                }
            }

            return response;
        }
    }

    [Fact]
    public async Task The_first_person_enrols_once_with_code_and_passkey_then_signs_in_and_out()
    {
        using var phone = new SoftwareAuthenticator();
        var browser = new Browser(app.CreateClient());
        await browser.OpenAsync("/setup");
        var enrol = JsonSerializer.Serialize(new { code = app.EnrollmentCode, displayName = "Testmensch" });

        // The guards: foreign origin, missing CSRF token, wrong content type.
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostJsonAsync("/setup/options", enrol, origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostJsonAsync("/setup/options", enrol, withCsrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostJsonAsync("/setup/options", enrol, contentType: "text/plain")).StatusCode);

        // A wrong code gets nothing.
        var wrong = await browser.PostJsonAsync("/setup/options", JsonSerializer.Serialize(new { code = new string('0', 48), displayName = "Testmensch" }));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        // A passkey without user verification is refused.
        var options = await browser.PostJsonAsync("/setup/options", enrol);
        Assert.Equal(HttpStatusCode.OK, options.StatusCode);
        var optionsJson = await options.Content.ReadAsStringAsync();
        Assert.Contains("\"userVerification\":\"required\"", optionsJson, StringComparison.Ordinal);
        phone.VerifiesUser = false;
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostJsonAsync("/setup/finish", phone.Create(optionsJson))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/")).StatusCode);

        // Someone else who also knows the code starts at the same time. Only the first to finish wins.
        using var secondPhone = new SoftwareAuthenticator();
        var second = new Browser(app.CreateClient());
        await second.OpenAsync("/setup");
        var secondOptions = await (await second.PostJsonAsync("/setup/options", enrol)).Content.ReadAsStringAsync();

        // The real enrolment.
        phone.VerifiesUser = true;
        optionsJson = await (await browser.PostJsonAsync("/setup/options", enrol)).Content.ReadAsStringAsync();
        var credential = phone.Create(optionsJson);
        var beforeFinish = browser.Clone();
        Assert.Equal(HttpStatusCode.OK, (await browser.PostJsonAsync("/setup/finish", credential)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await second.PostJsonAsync("/setup/finish", secondPhone.Create(secondOptions))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await second.GetAsync("/")).StatusCode);

        // The person's own name is protected from the first moment: Claude never learns who this is about.
        var enrolledId = Guid.Parse(phone.UserHandle is { } handle ? System.Text.Encoding.UTF8.GetString(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(handle)) : "");
        var protectedNames = await app.Factory.Services.GetRequiredService<Life.Web.Claude.ClaudeClient>().ProtectedNamesAsync(enrolledId);
        Assert.Contains(protectedNames, n => n.Name == "Testmensch");

        // The same answer a second time is worthless, even with the stolen ceremony cookie, and setup is closed for good.
        Assert.Equal(HttpStatusCode.BadRequest, (await beforeFinish.PostJsonAsync("/setup/finish", credential)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostJsonAsync("/setup/finish", credential)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/setup")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.PostJsonAsync("/setup/options", enrol)).StatusCode);

        // Sign out by POST with CSRF token, the session is dead afterwards.
        await browser.OpenAsync("/capture");
        var signOut = await browser.PostFormAsync("/logout");
        Assert.Equal("/login", signOut.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/")).StatusCode);

        // Sign in with the passkey.
        await browser.OpenAsync("/login");
        var request = await (await browser.PostJsonAsync("/login/options", "{}")).Content.ReadAsStringAsync();
        var assertion = phone.Get(request);
        var beforeSignIn = browser.Clone();
        Assert.Equal(HttpStatusCode.OK, (await browser.PostJsonAsync("/login/finish", assertion)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await beforeSignIn.PostJsonAsync("/login/finish", assertion)).StatusCode);

        // A recorded answer cannot be replayed, neither on the old nor on a new challenge.
        var thief = new Browser(app.CreateClient());
        await thief.OpenAsync("/login");
        Assert.Equal(HttpStatusCode.BadRequest, (await thief.PostJsonAsync("/login/finish", assertion)).StatusCode);
        await thief.PostJsonAsync("/login/options", "{}");
        Assert.Equal(HttpStatusCode.BadRequest, (await thief.PostJsonAsync("/login/finish", assertion)).StatusCode);

        // A broken signature, an unknown passkey, a foreign origin and a missing user verification are refused.
        request = await (await thief.PostJsonAsync("/login/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await thief.PostJsonAsync("/login/finish", phone.Get(request, breakSignature: true))).StatusCode);

        using var stranger = new SoftwareAuthenticator();
        request = await (await thief.PostJsonAsync("/login/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await thief.PostJsonAsync("/login/finish", stranger.Get(request))).StatusCode);

        phone.Origin = "https://evil.example";
        request = await (await thief.PostJsonAsync("/login/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await thief.PostJsonAsync("/login/finish", phone.Get(request))).StatusCode);
        phone.Origin = "https://localhost";

        phone.VerifiesUser = false;
        request = await (await thief.PostJsonAsync("/login/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await thief.PostJsonAsync("/login/finish", phone.Get(request))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await thief.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task A_ceremony_works_once_for_its_own_kind_and_only_for_five_minutes()
    {
        var ceremonies = app.Factory.Services.GetRequiredService<CeremonyStore>();
        var start = app.Clock.Now;
        try
        {
            var once = await ceremonies.BeginAsync(new Ceremony("get", "state", null, null));
            Assert.NotNull(await ceremonies.TakeAsync(once, "get"));
            Assert.Null(await ceremonies.TakeAsync(once, "get"));

            var wrongKind = await ceremonies.BeginAsync(new Ceremony("get", "state", null, null));
            Assert.Null(await ceremonies.TakeAsync(wrongKind, "create"));
            Assert.Null(await ceremonies.TakeAsync(wrongKind, "get"));

            var late = await ceremonies.BeginAsync(new Ceremony("get", "state", null, null));
            app.Clock.Now = start.AddMinutes(5).AddSeconds(1);
            Assert.Null(await ceremonies.TakeAsync(late, "get"));
            Assert.Null(await ceremonies.TakeAsync(new string('A', 43), "get"));
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task The_rate_limit_stops_after_its_attempts_and_opens_again_after_the_window()
    {
        var limiter = app.Factory.Services.GetRequiredService<RateLimiter>();
        var start = app.Clock.Now;
        try
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                Assert.True(await limiter.AllowAsync("test-purpose", 3, TimeSpan.FromMinutes(15)));
            }

            Assert.False(await limiter.AllowAsync("test-purpose", 3, TimeSpan.FromMinutes(15)));
            Assert.True(await limiter.AllowAsync("other-purpose", 3, TimeSpan.FromMinutes(15)));
            app.Clock.Now = start.AddMinutes(16);
            Assert.True(await limiter.AllowAsync("test-purpose", 3, TimeSpan.FromMinutes(15)));
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task Sign_in_pages_load_the_passkey_script_only_with_the_request_nonce()
    {
        var client = app.CreateClient();
        var response = await client.GetAsync("/login");
        var html = await response.Content.ReadAsStringAsync();
        var nonce = Regex.Match(response.Headers.GetValues("Content-Security-Policy").Single(), "'nonce-([^']+)'").Groups[1].Value;
        Assert.Matches("<script src=\"/js/passkey\\.js\\?v=[^\"]+\" nonce=\"" + Regex.Escape(nonce) + "\"></script>", html);
        Assert.Single(Regex.Matches(html, "<script"));
    }
}
