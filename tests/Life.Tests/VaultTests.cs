using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Auth;
using Life.Web.Data;
using Life.Web.Vault;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>
/// The vault: the server only sees opaque blocks. These tests check the lock, the form checks and that one person never
/// reaches another person's blocks. The crypto itself is tested in tests/js against a vector of the old app. Invented data only.
/// </summary>
[Collection("app")]
public sealed partial class VaultTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private const string Salt = "AAECAwQFBgcICQoLDA0ODw==";

    private static readonly string KeyBlock = Convert.ToBase64String(RandomNumberGenerator.GetBytes(60));

    private static string Block(int bytes = 64) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes));

    private VaultRepository Vault => app.Factory.Services.GetRequiredService<VaultRepository>();

    /// <summary>A signed-in browser on the vault page: session, CSRF cookie and token, own origin.</summary>
    private sealed class Visitor(HttpClient client, string token, string sessionHash, Guid userId)
    {
        public Guid UserId { get; } = userId;

        public string SessionHash { get; } = sessionHash;

        public HttpClient Client { get; } = client;

        public Task<HttpResponseMessage> GetAsync(string path) => Client.GetAsync(new Uri(path, UriKind.Relative));

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object body, string origin = "https://localhost", bool withToken = true)
        {
            var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
            request.Headers.Add("Origin", origin);
            if (withToken)
            {
                request.Headers.Add("RequestVerificationToken", token);
            }

            return Client.SendAsync(request);
        }

        public Task<HttpResponseMessage> PostAsync(string path, object body) => SendAsync(HttpMethod.Post, path, body);
    }

    private async Task<Visitor> VisitAsync(string name = "Testmensch")
    {
        var (userId, client) = await app.SignedInAsync(name);
        var session = client.DefaultRequestHeaders.GetValues("Cookie").Single().Split('=', 2)[1];
        var page = await client.GetAsync(new Uri("/vault", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = TokenPattern().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        return new Visitor(client, token, Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(session))), userId);
    }

    private async Task<Visitor> OpenVisitAsync(string name = "Testmensch")
    {
        var visitor = await VisitAsync(name);
        await Vault.OpenAsync(visitor.SessionHash);
        return visitor;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store, max-age=0", response.Headers.CacheControl?.ToString());
        return JsonElement.Parse(await response.Content.ReadAsStringAsync());
    }

    private static object Setup(string? salt = Salt, int iterations = VaultRules.Iterations, string? pass = null, string? recovery = null)
        => new { salt, iterations, passBlock = pass ?? KeyBlock, recoveryBlock = recovery ?? KeyBlock };

    [Fact]
    public void The_form_checks_accept_only_the_old_shapes()
    {
        Assert.True(VaultRules.SaltOk(Salt));
        Assert.False(VaultRules.SaltOk("AAECAwQFBgcICQoLDA0ODw"));
        Assert.False(VaultRules.SaltOk("AAECAwQFBgcICQoLDA0OD!="));
        Assert.True(VaultRules.IterationsOk(600_000));
        Assert.False(VaultRules.IterationsOk(599_999));
        Assert.False(VaultRules.IterationsOk(5_000_001));
        Assert.True(VaultRules.BlockOk(Block()));
        Assert.False(VaultRules.BlockOk(null));
        Assert.False(VaultRules.BlockOk(new string('A', 36)));
        Assert.False(VaultRules.BlockOk(new string('A', 41)));
        Assert.False(VaultRules.BlockOk("<script>alert(1)</script>AAAAAAAAAAAAAAAAAAAA"));
        Assert.True(VaultRules.BlockOk(new string('A', VaultRules.BlockMax)));
        Assert.False(VaultRules.BlockOk(new string('A', VaultRules.BlockMax + 4)));
        Assert.False(VaultRules.BlockOk(Block(200), VaultRules.KeyBlockMax));
    }

    [Fact]
    public async Task Without_the_lock_nothing_is_readable_or_writable()
    {
        var visitor = await VisitAsync();
        Assert.False((await JsonAsync(await visitor.GetAsync("/vault/api/head"))).GetProperty("open").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync("/vault/api/blocks")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsync("/vault/api/setup", Setup())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsync("/vault/api/blocks", new { block = Block() })).StatusCode);
        Assert.Null(await Vault.HeadAsync(visitor.UserId));

        // Signed out, the endpoints send the person to sign in.
        var stranger = app.CreateClient();
        Assert.NotEqual(HttpStatusCode.OK, (await stranger.GetAsync(new Uri("/vault/api/head", UriKind.Relative))).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await stranger.GetAsync(new Uri("/vault", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task A_fresh_passkey_of_the_same_person_opens_the_lock_of_this_session_only()
    {
        var visitor = await VisitAsync();
        using var phone = new SoftwareAuthenticator();
        phone.BelongTo(visitor.UserId);
        await app.Factory.Services.GetRequiredService<Database>().AsUserAsync(visitor.UserId, (connection, transaction) => connection.ExecuteAsync(
            """
            insert into passkeys (credential_id, user_id, public_key, name, sign_count, transports, is_user_verified, is_backup_eligible, is_backed_up, attestation_object, client_data_json, created_at)
            values (@Id, @UserId, @Key, null, 0, '{internal}', true, false, false, '\x00', '\x00', now())
            """, new { Id = phone.CredentialId, visitor.UserId, Key = phone.CoseKey }, transaction));

        // Guards first: foreign origin and missing token.
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.SendAsync(HttpMethod.Post, "/vault/confirm/options", "{}", origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.SendAsync(HttpMethod.Post, "/vault/confirm/options", "{}", withToken: false)).StatusCode);

        // Without user verification nothing opens.
        phone.VerifiesUser = false;
        var options = await (await visitor.PostAsync("/vault/confirm/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/confirm/finish", phone.Get(options))).StatusCode);
        Assert.False((await JsonAsync(await visitor.GetAsync("/vault/api/head"))).GetProperty("open").GetBoolean());

        // Another person's passkey does not open this person's lock.
        var other = await VisitAsync("Andere Testperson");
        phone.VerifiesUser = true;
        options = await (await other.PostAsync("/vault/confirm/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsync("/vault/confirm/finish", phone.Get(options))).StatusCode);
        Assert.False((await JsonAsync(await other.GetAsync("/vault/api/head"))).GetProperty("open").GetBoolean());

        // The real confirmation, once.
        options = await (await visitor.PostAsync("/vault/confirm/options", "{}")).Content.ReadAsStringAsync();
        Assert.Contains("\"userVerification\":\"required\"", options, StringComparison.Ordinal);
        var answer = phone.Get(options);
        Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/vault/confirm/finish", answer)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/confirm/finish", answer)).StatusCode);
        var head = await JsonAsync(await visitor.GetAsync("/vault/api/head"));
        Assert.True(head.GetProperty("open").GetBoolean());
        Assert.False(head.GetProperty("exists").GetBoolean());

        // A second session of the same person stays closed.
        var (_, second) = await app.SignedInAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await second.GetAsync(new Uri("/vault/api/blocks", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task The_lock_closes_after_five_quiet_minutes_and_on_close_and_each_use_extends_it()
    {
        var visitor = await OpenVisitAsync();
        var start = app.Clock.Now;
        try
        {
            app.Clock.Now = start.AddMinutes(4);
            Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/vault/api/blocks")).StatusCode);
            app.Clock.Now = start.AddMinutes(8);
            Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/vault/api/blocks")).StatusCode);
            app.Clock.Now = start.AddMinutes(13).AddSeconds(1);
            Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync("/vault/api/blocks")).StatusCode);

            await Vault.OpenAsync(visitor.SessionHash);
            Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/vault/api/blocks")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/vault/api/close", "{}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync("/vault/api/blocks")).StatusCode);
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task Setup_takes_only_the_right_form_and_happens_once()
    {
        var visitor = await OpenVisitAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/setup", Setup(salt: "kurz"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/setup", Setup(iterations: 1000))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/setup", Setup(pass: "nicht base64!"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/setup", Setup(recovery: Block(300)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/setup", "kein json")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.SendAsync(HttpMethod.Post, "/vault/api/setup", Setup(), origin: "https://evil.example")).StatusCode);

        // Blocks need a vault first.
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/blocks", new { block = Block() })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/vault/api/setup", Setup())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/setup", Setup(pass: Block(60)))).StatusCode);
        var head = (await JsonAsync(await visitor.GetAsync("/vault/api/head"))).GetProperty("head");
        Assert.Equal(Salt, head.GetProperty("salt").GetString());
        Assert.Equal(VaultRules.Iterations, head.GetProperty("iterations").GetInt32());
        Assert.Equal(KeyBlock, head.GetProperty("passBlock").GetString());
        Assert.Equal(KeyBlock, head.GetProperty("recoveryBlock").GetString());

        // A new passphrase replaces only the passphrase wrapping.
        var newPass = Block(60);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/passphrase", new { salt = Salt, iterations = 10, passBlock = newPass })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/vault/api/passphrase", new { salt = "BAECAwQFBgcICQoLDA0ODw==", iterations = 700_000, passBlock = newPass })).StatusCode);
        head = (await JsonAsync(await visitor.GetAsync("/vault/api/head"))).GetProperty("head");
        Assert.Equal(newPass, head.GetProperty("passBlock").GetString());
        Assert.Equal(KeyBlock, head.GetProperty("recoveryBlock").GetString());
        Assert.Equal(700_000, head.GetProperty("iterations").GetInt32());
    }

    [Fact]
    public async Task Blocks_stay_with_their_person_and_clearing_needs_the_word()
    {
        var owner = await OpenVisitAsync();
        var thief = await OpenVisitAsync("Andere Testperson");
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/vault/api/setup", Setup())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await thief.PostAsync("/vault/api/setup", Setup())).StatusCode);

        var first = Block();
        var id = (await JsonAsync(await owner.PostAsync("/vault/api/blocks", new { block = first }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/vault/api/blocks", new { block = "kurz" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/vault/api/blocks", new { block = new string('A', VaultRules.BlockMax + 4) })).StatusCode);

        var blocks = await JsonAsync(await owner.GetAsync("/vault/api/blocks"));
        Assert.Equal(first, Assert.Single(blocks.EnumerateArray()).GetProperty("block").GetString());

        // The other person sees nothing, changes nothing, deletes nothing.
        Assert.Empty((await JsonAsync(await thief.GetAsync("/vault/api/blocks"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await thief.SendAsync(HttpMethod.Put, $"/vault/api/blocks/{id}", new { block = Block() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await thief.SendAsync(HttpMethod.Delete, $"/vault/api/blocks/{id}", "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await thief.PostAsync("/vault/api/clear", new { confirm = "LÖSCHEN" })).StatusCode);
        Assert.Single((await JsonAsync(await owner.GetAsync("/vault/api/blocks"))).EnumerateArray());

        // Even a mistake in the query would not cross people: row level security holds as the second layer.
        var stolen = await app.Factory.Services.GetRequiredService<Database>().AsUserAsync(thief.UserId, (connection, transaction) =>
            connection.ExecuteScalarAsync<long>("select count(*) from vault_blocks", transaction: transaction));
        Assert.Equal(0, stolen);

        var second = Block();
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(HttpMethod.Put, $"/vault/api/blocks/{id}", new { block = second })).StatusCode);
        Assert.Equal(second, Assert.Single((await JsonAsync(await owner.GetAsync("/vault/api/blocks"))).EnumerateArray()).GetProperty("block").GetString());

        // Clearing needs the typed word, then everything is gone.
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/vault/api/clear", new { confirm = "löschen" })).StatusCode);
        Assert.NotNull(await Vault.HeadAsync(owner.UserId));
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(HttpMethod.Delete, $"/vault/api/blocks/{id}", "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/vault/api/clear", new { confirm = "LÖSCHEN" })).StatusCode);
        Assert.Null(await Vault.HeadAsync(owner.UserId));
        Assert.False((await JsonAsync(await owner.GetAsync("/vault/api/head"))).GetProperty("exists").GetBoolean());
    }

    [Fact]
    public async Task The_vault_holds_at_most_its_limit_of_entries()
    {
        var visitor = await OpenVisitAsync();
        Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/vault/api/setup", Setup())).StatusCode);
        await using (var admin = new Npgsql.NpgsqlConnection(app.AdminDatabaseConnection))
        {
            await admin.ExecuteAsync("insert into vault_blocks (user_id, block) select @UserId, @Block from generate_series(1, @Count)", new { visitor.UserId, Block = Block(), Count = VaultRules.MaxEntries - 1 });
        }

        Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/vault/api/blocks", new { block = Block() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsync("/vault/api/blocks", new { block = Block() })).StatusCode);
    }

    [Fact]
    public async Task Heute_shows_a_neutral_line_from_six_in_the_evening_until_the_question_is_answered()
    {
        var start = app.Clock.Now;
        try
        {
            // A fixed evening, close together: the session must not run idle between the steps, whatever the real time of day.
            var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
            var day = TimeZoneInfo.ConvertTime(start, berlin).Date;
            DateTimeOffset At(double hour) => new DateTimeOffset(day.AddHours(hour), berlin.GetUtcOffset(day.AddHours(hour))).ToUniversalTime();

            app.Clock.Now = At(18.2);
            var visitor = await OpenVisitAsync();
            Assert.False(await Vault.QuestionOpenAsync(visitor.UserId));
            Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/vault/api/setup", Setup())).StatusCode);

            app.Clock.Now = At(17.8);
            Assert.False(await Vault.QuestionOpenAsync(visitor.UserId));
            Assert.DoesNotContain("Eine Frage ist noch offen", await visitor.Client.GetStringAsync(new Uri("/", UriKind.Relative)), StringComparison.Ordinal);

            app.Clock.Now = At(18.4);
            await Vault.OpenAsync(visitor.SessionHash);
            var heute = await visitor.Client.GetStringAsync(new Uri("/", UriKind.Relative));
            Assert.Contains("<a href=\"/vault\">Eine Frage ist noch offen</a>", heute, StringComparison.Ordinal);

            Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/vault/api/answered", "{}")).StatusCode);
            Assert.False(await Vault.QuestionOpenAsync(visitor.UserId));
            Assert.DoesNotContain("Eine Frage ist noch offen", await visitor.Client.GetStringAsync(new Uri("/", UriKind.Relative)), StringComparison.Ordinal);
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task The_page_is_an_uncached_shell_with_its_scripts_and_Leben_links_to_it()
    {
        var (_, client) = await app.SignedInAsync();
        var response = await client.GetAsync(new Uri("/vault", UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var nonce = Regex.Match(response.Headers.GetValues("Content-Security-Policy").Single(), "'nonce-([^']+)'").Groups[1].Value;
        foreach (var script in new[] { "vault-crypto", "vault-plan", "vault" })
        {
            Assert.Matches("<script src=\"/js/" + script + "\\.js\\?v=[^\"]+\" nonce=\"" + Regex.Escape(nonce) + "\"></script>", html);
        }

        Assert.Contains("<div id=\"vault\"", html, StringComparison.Ordinal);

        var leben = await client.GetStringAsync(new Uri("/leben", UriKind.Relative));
        Assert.Contains("<h1 id=\"life-title\">Leben</h1>", leben, StringComparison.Ordinal);
        // Visible since 8.12.2026 (Peter): hiding it protected nothing, the content is encrypted anyway.
        Assert.Contains("href=\"/vault\"", leben, StringComparison.Ordinal);
        Assert.DoesNotContain("vault-door", leben, StringComparison.Ordinal);
    }
}
