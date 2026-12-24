using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Data;
using Life.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>Settings: passkeys only after a fresh confirmation, names Claude never sees, sessions, theme, export. Invented data only.</summary>
[Collection("app")]
public sealed partial class SettingsTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private SettingsRepository Settings => app.Factory.Services.GetRequiredService<SettingsRepository>();

    private Database Database => app.Factory.Services.GetRequiredService<Database>();

    private sealed record Visitor(Guid UserId, HttpClient Client, string Token, string SessionHash);

    private async Task<Visitor> VisitAsync(string name = "Testmensch")
    {
        var (userId, client) = await app.SignedInAsync(name);
        var session = client.DefaultRequestHeaders.GetValues("Cookie").Single().Split('=', 2)[1];
        var page = await client.GetAsync(new Uri("/settings", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        return new Visitor(userId, client, TokenPattern().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value, Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(session))));
    }

    private static Task<HttpResponseMessage> JsonAsync(Visitor visitor, string path, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Add("Origin", "https://localhost");
        request.Headers.Add("RequestVerificationToken", visitor.Token);
        return visitor.Client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> FormAsync(Visitor visitor, string path, params (string Key, string Value)[] fields)
        => visitor.Client.PostAsync(new Uri(path, UriKind.Relative), new FormUrlEncodedContent([.. fields.Append(("__RequestVerificationToken", visitor.Token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))]));

    private async Task EnrolAsync(Guid userId, SoftwareAuthenticator phone, string? name = null)
    {
        phone.BelongTo(userId);
        await Database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            """
            insert into passkeys (credential_id, user_id, public_key, name, sign_count, transports, is_user_verified, is_backup_eligible, is_backed_up, attestation_object, client_data_json, created_at)
            values (@Id, @UserId, @Key, @Name, 0, '{internal}', true, false, false, '\x00', '\x00', now())
            """, new { Id = phone.CredentialId, UserId = userId, Key = phone.CoseKey, Name = name }, transaction));
    }

    private static async Task ConfirmAsync(Visitor visitor, SoftwareAuthenticator phone)
    {
        var options = await (await JsonAsync(visitor, "/confirm/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, (await JsonAsync(visitor, "/confirm/finish", phone.Get(options))).StatusCode);
    }

    [Fact]
    public async Task Every_form_that_posts_carries_its_form_token()
    {
        // Found by the browser run: a hand-written form without the token made "Abmelden" fail with 400.
        var (_, client) = await app.SignedInAsync();
        var html = await client.GetStringAsync(new Uri("/settings", UriKind.Relative));
        var forms = Regex.Matches(html, "<form[^>]*method=\"post\"[^>]*>(.*?)</form>", RegexOptions.Singleline);
        Assert.NotEmpty(forms);
        Assert.All(forms, form => Assert.Contains("__RequestVerificationToken", form.Groups[1].Value, StringComparison.Ordinal));
        Assert.Contains(forms, form => form.Value.Contains("action=\"/logout\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_new_passkey_needs_a_fresh_confirmation_of_this_session_and_the_last_one_stays()
    {
        var visitor = await VisitAsync();
        using var phone = new SoftwareAuthenticator();
        await EnrolAsync(visitor.UserId, phone, "iPhone");

        // Without a confirmation a stolen session gets no options.
        Assert.Equal(HttpStatusCode.BadRequest, (await JsonAsync(visitor, "/passkeys/add/options", "{\"name\":\"iPad\"}")).StatusCode);

        // Another person's passkey confirms nothing here.
        var other = await VisitAsync("Andere Testperson");
        var foreignOptions = await (await JsonAsync(other, "/confirm/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await JsonAsync(other, "/confirm/finish", phone.Get(foreignOptions))).StatusCode);
        Assert.False(await Settings.IsConfirmedAsync(other.SessionHash));

        await ConfirmAsync(visitor, phone);
        Assert.True(await Settings.IsConfirmedAsync(visitor.SessionHash));
        Assert.Equal(HttpStatusCode.BadRequest, (await JsonAsync(visitor, "/passkeys/add/options", JsonSerializer.Serialize(new { name = new string('x', 41) }))).StatusCode);
        var creation = await (await JsonAsync(visitor, "/passkeys/add/options", "{\"name\":\"iPad\"}")).Content.ReadAsStringAsync();
        using var tablet = new SoftwareAuthenticator();
        var answer = tablet.Create(creation);
        Assert.Equal(HttpStatusCode.OK, (await JsonAsync(visitor, "/passkeys/add/finish", answer)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await JsonAsync(visitor, "/passkeys/add/finish", answer)).StatusCode);
        var keys = await Settings.PasskeysAsync(visitor.UserId);
        Assert.Equal(["iPhone", "iPad"], keys.Select(k => k.Name));

        // The new passkey signs in as this person.
        var login = await (await JsonAsync(visitor, "/confirm/options", "{}")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, (await JsonAsync(visitor, "/confirm/finish", tablet.Get(login))).StatusCode);
        Assert.NotNull((await Settings.PasskeysAsync(visitor.UserId)).Single(k => k.Name == "iPad").LastUsedAt);

        // Removing after five minutes needs a new confirmation; the last passkey always stays.
        var start = app.Clock.Now;
        try
        {
            app.Clock.Now = start.AddMinutes(6);
            var refused = await (await FormAsync(visitor, "/settings?handler=RemovePasskey", ("id", keys[1].Id))).Content.ReadAsStringAsync();
            Assert.Contains("Bestätige zuerst mit deinem Passkey.", refused, StringComparison.Ordinal);
            await ConfirmAsync(visitor, phone);
            Assert.Equal(HttpStatusCode.Redirect, (await FormAsync(visitor, "/settings?handler=RemovePasskey", ("id", keys[1].Id))).StatusCode);
            var last = await (await FormAsync(visitor, "/settings?handler=RemovePasskey", ("id", keys[0].Id))).Content.ReadAsStringAsync();
            Assert.Contains("Der letzte Passkey bleibt", last, StringComparison.Ordinal);
            Assert.Equal(["iPhone"], (await Settings.PasskeysAsync(visitor.UserId)).Select(k => k.Name));
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task Names_can_be_added_and_learned_ones_removed_but_own_and_people_names_stay()
    {
        var visitor = await VisitAsync();
        var stranger = await VisitAsync("Andere Testperson");
        Assert.Null(await app.Factory.Services.GetRequiredService<Life.Web.People.PeopleRepository>().AddAsync(visitor.UserId, "Erika Beispiel", "friends"));
        await Database.AsUserAsync(visitor.UserId, (connection, transaction) => connection.ExecuteAsync(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, 'Erfundenstadt', 'place', 'learned'), (@UserId, 'Testmensch', 'person', 'self')", new { visitor.UserId }, transaction));

        Assert.Contains("zwei bis achtzig", await (await FormAsync(visitor, "/settings?handler=AddName", ("name", "X"), ("kind", "person"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("Person, Firma oder Ort", await (await FormAsync(visitor, "/settings?handler=AddName", ("name", "Beispiel GmbH"), ("kind", "planet"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await FormAsync(visitor, "/settings?handler=AddName", ("name", " Beispiel GmbH "), ("kind", "company"))).StatusCode);

        var names = await Settings.NamesAsync(visitor.UserId);
        Assert.Equal(["Beispiel GmbH", "Erfundenstadt"], names.Where(n => n.Removable).Select(n => n.Name).Order());
        Assert.False(names.Single(n => n.Name == "Erika Beispiel").Removable);
        Assert.False(names.Single(n => n.Name == "Testmensch").Removable);

        foreach (var name in names)
        {
            Assert.False(await Settings.RemoveNameAsync(stranger.UserId, name.Id));
            await FormAsync(visitor, "/settings?handler=RemoveName", ("id", name.Id.ToString()));
        }

        Assert.Equal(["Erika Beispiel", "Testmensch"], (await Settings.NamesAsync(visitor.UserId)).Select(n => n.Name).Order());
    }

    [Theory]
    [InlineData(null, "dark")]
    [InlineData("dark", "dark")]
    [InlineData("light", "light")]
    [InlineData("system", "system")]
    [InlineData("\"><script>", "dark")]
    public void Only_a_known_theme_counts_and_everything_else_is_dark(string? cookie, string theme)
        => Assert.Equal(theme, Life.Web.Pages.SettingsModel.ThemeOf(cookie));

    [Fact]
    public async Task Theme_is_a_cookie_of_the_device_and_signing_out_everywhere_ends_every_session()
    {
        var visitor = await VisitAsync();
        // Without a choice Life is dark, whatever the device says (Peter, 24.12.2026).
        Assert.Contains("<html lang=\"de\" data-theme=\"dark\">", await visitor.Client.GetStringAsync(new Uri("/", UriKind.Relative)), StringComparison.Ordinal);
        var dark = await FormAsync(visitor, "/settings?handler=Theme", ("theme", "dark"));
        var cookie = dark.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-theme=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        visitor.Client.DefaultRequestHeaders.Add("Cookie", "__Host-life-theme=dark");
        var html = await visitor.Client.GetStringAsync(new Uri("/", UriKind.Relative));
        Assert.Contains("<html lang=\"de\" data-theme=\"dark\">", html, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"color-scheme\" content=\"dark\" />", html, StringComparison.Ordinal);

        var (_, second) = await app.SignedInAsync();
        var otherSession = await app.SignedInAsync();
        var settingsPage = await visitor.Client.GetStringAsync(new Uri("/settings", UriKind.Relative));
        Assert.Contains("action=\"/logout\"", settingsPage, StringComparison.Ordinal);
        var ended = await FormAsync(visitor, "/settings?handler=EndAll");
        Assert.Equal("/login", ended.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await visitor.Client.GetAsync(new Uri("/", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await otherSession.Client.GetAsync(new Uri("/", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync(new Uri("/", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task The_export_holds_the_person_s_own_data_and_no_secrets()
    {
        var visitor = await VisitAsync();
        var stranger = await VisitAsync("Andere Testperson");
        await app.Factory.Services.GetRequiredService<TodayRepository>().AddAsync(visitor.UserId, "Erfundener eigener Eintrag");
        await app.Factory.Services.GetRequiredService<TodayRepository>().AddAsync(stranger.UserId, "Erfundener fremder Eintrag");

        var response = await FormAsync(visitor, "/settings?handler=Export");
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("life-export-", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        using var export = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("life.export.v1", export.RootElement.GetProperty("format").GetString());
        Assert.Equal("Testmensch", export.RootElement.GetProperty("user").GetProperty("display_name").GetString());
        var items = export.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("text").GetString()).ToList();
        Assert.Contains("Erfundener eigener Eintrag", items);
        Assert.DoesNotContain("Erfundener fremder Eintrag", items);
        foreach (var secret in new[] { "passkeys", "sessions", "whoop_links", "oauth_states", "push_subscriptions", "vaults", "vault_blocks", "appointments", "calendars" })
        {
            Assert.DoesNotContain(secret, SettingsRepository.ExportTables);
            Assert.False(export.RootElement.TryGetProperty(secret, out _));
        }
    }
}
