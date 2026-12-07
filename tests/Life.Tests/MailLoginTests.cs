using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace Life.Tests;

[CollectionDefinition("mail")]
public sealed class MailGroup : ICollectionFixture<AppFixture>;

/// <summary>
/// Setup and sign-in with a code by mail. Own database, because the setup needs an unclaimed one.
/// One test with steps, because each step builds on the person the setup created.
/// </summary>
[Collection("mail")]
public sealed partial class MailLoginTests(AppFixture app)
{
    private const string Address = "erfunden.person@beispiel.invalid";

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("Code: ([0-9]{8})")]
    private static partial Regex CodePattern();

    private static async Task<HttpResponseMessage> FormAsync(HttpClient client, string page, string target, params (string Key, string Value)[] fields)
    {
        var html = await client.GetStringAsync(new Uri(page, UriKind.Relative));
        var token = TokenPattern().Match(html).Groups[1].Value;
        using var content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)), new("__RequestVerificationToken", token)]);
        using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = content };
        request.Headers.Add("Origin", "https://localhost");
        return await client.SendAsync(request);
    }

    private static string? Cookie(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues("Set-Cookie", out var values) ? values.FirstOrDefault(v => v.StartsWith(name + "=", StringComparison.Ordinal)) : null;

    private string LastCode() => CodePattern().Match(app.Mail.Sent[^1].Text).Groups[1].Value;

    private sealed class Recorder(HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(answer) };
        }
    }

    [Fact]
    public async Task Cloudflare_gets_only_sender_recipient_subject_and_text_with_the_send_only_token()
    {
        var directory = Directory.CreateTempSubdirectory("life-mail-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "db_app_connection"), "Host=localhost;Database=x;Username=y;Password=" + new string('z', 32));
            await File.WriteAllTextAsync(Path.Combine(directory, "enrollment_code"), new string('e', 40));
            await File.WriteAllTextAsync(Path.Combine(directory, "anthropic_api_key"), "test-only-not-a-real-key-" + new string('k', 20));
            await File.WriteAllTextAsync(Path.Combine(directory, "cloudflare_account_id"), "0123456789abcdef0123456789abcdef");
            await File.WriteAllTextAsync(Path.Combine(directory, "cloudflare_mail_token"), "test-only-token-" + new string('t', 30));
            await File.WriteAllTextAsync(Path.Combine(directory, "mail_from"), "life@beispiel.invalid");
            var secrets = Life.Web.Configuration.SecretFiles.Load(directory);

            using var ok = new Recorder(HttpStatusCode.OK, """{"success":true,"errors":[],"result":{"message_id":"m"}}""");
            using var http = new HttpClient(ok);
            await new Life.Web.Mail.CloudflareMailSender(http, secrets).SendAsync("erfunden@beispiel.invalid", "Betreff", "Text", CancellationToken.None);
            Assert.Equal("https://api.cloudflare.com/client/v4/accounts/0123456789abcdef0123456789abcdef/email/sending/send", ok.Request!.RequestUri!.ToString());
            Assert.Equal("Bearer", ok.Request.Headers.Authorization!.Scheme);
            using var json = System.Text.Json.JsonDocument.Parse(ok.Body);
            Assert.Equal(["from", "to", "subject", "text"], json.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.Equal("life@beispiel.invalid", json.RootElement.GetProperty("from").GetString());

            using var refused = new Recorder(HttpStatusCode.Forbidden, """{"success":false,"errors":[{"code":10204,"message":"sender not configured"}],"result":null}""");
            using var http2 = new HttpClient(refused);
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => new Life.Web.Mail.CloudflareMailSender(http2, secrets).SendAsync("erfunden@beispiel.invalid", "Betreff", "Text", CancellationToken.None));
            Assert.Equal("Cloudflare answered 403 10204", error.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Setup_and_sign_in_by_mail_follow_the_rules_of_the_standard()
    {
        await using var admin = new NpgsqlConnection(app.AdminDatabaseConnection);

        // ----- setup ---------------------------------------------------------------------------
        using var first = app.CreateClient();
        Assert.Contains("Mit Mail einrichten", await first.GetStringAsync(new Uri("/setup", UriKind.Relative)), StringComparison.Ordinal);
        var wrong = await FormAsync(first, "/setup", "/setup?handler=Mail", ("code", "falsch"), ("displayName", "Erfundene Person"), ("email", Address));
        Assert.Contains("stimmen nicht", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.False(await admin.ExecuteScalarAsync<bool>("select claimed_at is not null from setup_state"));

        var setup = await FormAsync(first, "/setup", "/setup?handler=Mail", ("code", app.EnrollmentCode), ("displayName", "Erfundene Person"), ("email", "  Erfunden.Person@Beispiel.INVALID "));
        Assert.Equal(HttpStatusCode.Redirect, setup.StatusCode);
        Assert.NotNull(Cookie(setup, "__Host-life-session"));
        Assert.Equal(Address, await admin.ExecuteScalarAsync<string>("select email from users"));
        Assert.Equal(3, await admin.ExecuteScalarAsync<int>("select count(*) from protected_names where origin = 'self'"));
        Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync(new Uri("/setup", UriKind.Relative))).StatusCode);

        // ----- an unknown address gets the same answer and no mail ------------------------------
        using var stranger = app.CreateClient();
        var unknown = await FormAsync(stranger, "/login", "/login?handler=Mail", ("email", "niemand@beispiel.invalid"));
        Assert.Equal("/login/code", unknown.Headers.Location?.OriginalString);
        Assert.NotNull(Cookie(unknown, "__Host-life-login"));
        Assert.Empty(app.Mail.Sent);

        // ----- the known address, written differently -------------------------------------------
        using var phone = app.CreateClient();
        var asked = await FormAsync(phone, "/login", "/login?handler=Mail", ("email", "ERFUNDEN.person@beispiel.invalid"));
        Assert.Equal("/login/code", asked.Headers.Location?.OriginalString);
        Assert.Equal(Address, Assert.Single(app.Mail.Sent).Recipient);
        var code = LastCode();
        var stored = await admin.QuerySingleAsync<(byte[] CodeHash, short Attempts)>("select code_hash, attempts from login_codes");
        Assert.DoesNotContain(code, Convert.ToHexString(stored.CodeHash), StringComparison.Ordinal);

        // The code works only in the browser that asked: the stranger's flow does not know it.
        var elsewhere = await FormAsync(stranger, "/login/code", "/login/code", ("code", code));
        Assert.Equal(HttpStatusCode.OK, elsewhere.StatusCode);
        Assert.Null(Cookie(elsewhere, "__Host-life-session"));

        // Four wrong tries still leave the right one.
        for (var i = 0; i < 4; i++)
        {
            Assert.Contains("stimmt nicht", await (await FormAsync(phone, "/login/code", "/login/code", ("code", "00000000"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var signedIn = await FormAsync(phone, "/login/code", "/login/code", ("code", code));
        Assert.Equal("/", signedIn.Headers.Location?.OriginalString);
        Assert.NotNull(Cookie(signedIn, "__Host-life-session"));
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync(new Uri("/", UriKind.Relative))).StatusCode);

        // ----- once only, five tries, ten minutes, only the newest ------------------------------
        using var again = app.CreateClient();
        await FormAsync(again, "/login", "/login?handler=Mail", ("email", Address));
        Assert.Null(Cookie(await FormAsync(again, "/login/code", "/login/code", ("code", code)), "__Host-life-session"));

        var fresh = LastCode();
        for (var i = 0; i < 5; i++)
        {
            await FormAsync(again, "/login/code", "/login/code", ("code", fresh == "11111111" ? "22222222" : "11111111"));
        }

        var sixth = await FormAsync(again, "/login/code", "/login/code", ("code", fresh));
        Assert.Equal(HttpStatusCode.OK, sixth.StatusCode);
        Assert.Contains("stimmt nicht", await sixth.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(Cookie(sixth, "__Host-life-session"));

        using var late = app.CreateClient();
        await FormAsync(late, "/login", "/login?handler=Mail", ("email", Address));
        var lateCode = LastCode();
        var start = app.Clock.Now;
        try
        {
            app.Clock.Now = start.AddMinutes(10).AddSeconds(1);
            Assert.Null(Cookie(await FormAsync(late, "/login/code", "/login/code", ("code", lateCode)), "__Host-life-session"));
        }
        finally
        {
            app.Clock.Now = start;
        }

        using var older = app.CreateClient();
        using var newer = app.CreateClient();
        await FormAsync(older, "/login", "/login?handler=Mail", ("email", Address));
        var olderCode = LastCode();
        await FormAsync(newer, "/login", "/login?handler=Mail", ("email", Address));
        Assert.Null(Cookie(await FormAsync(older, "/login/code", "/login/code", ("code", olderCode)), "__Host-life-session"));
        Assert.NotNull(Cookie(await FormAsync(newer, "/login/code", "/login/code", ("code", LastCode())), "__Host-life-session"));

        // ----- at most five codes per address and hour --------------------------------------------
        using var flood = app.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            await FormAsync(flood, "/login", "/login?handler=Mail", ("email", Address));
        }

        Assert.Equal(5, app.Mail.Sent.Count);

        // ----- a failing mail server changes nothing in the answer ---------------------------------
        app.Mail.Fails = true;
        try
        {
            using var offline = app.CreateClient();
            Assert.Equal("/login/code", (await FormAsync(offline, "/login", "/login?handler=Mail", ("email", "anders@beispiel.invalid"))).Headers.Location?.OriginalString);
        }
        finally
        {
            app.Mail.Fails = false;
        }
    }
}
