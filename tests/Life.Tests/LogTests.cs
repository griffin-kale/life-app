using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Data;
using Life.Web.Log;
using Life.Web.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>The logbook with search and the feedback form. Invented data only.</summary>
[Collection("app")]
public sealed partial class LogTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private Database Database => app.Factory.Services.GetRequiredService<Database>();

    private Task<Guid> ItemAsync(Guid userId, string text, string type = "thought", string status = "sorted", string? title = null, string? note = null)
        => Database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<Guid>(
            "insert into items (user_id, text, type, status, title, note) values (@UserId, @Text, @Type, @Status, @Title, @Note) returning id",
            new { UserId = userId, Text = text, Type = type, Status = status, Title = title, Note = note }, transaction));

    [Fact]
    public async Task The_search_finds_text_title_and_note_and_takes_wildcards_literally()
    {
        var (userId, client) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync("Andere Testperson");
        var log = app.Factory.Services.GetRequiredService<LogRepository>();
        await ItemAsync(userId, "Erfundener Gedanke über Gärten");
        await ItemAsync(userId, "Etwas anderes", title: "Titel mit Garten");
        await ItemAsync(userId, "Drittes", note: "Notiz zum gARTEN");
        await ItemAsync(userId, "100% sicher_ganz", type: "quote");
        await ItemAsync(userId, "Erledigter Garten", status: "done");
        await ItemAsync(userId, "Archivierter Garten", status: "archived");
        await ItemAsync(stranger, "Fremder Garten");

        Assert.Equal(["Erledigter Garten", "Drittes", "Etwas anderes"], (await log.SearchAsync(userId, "garten", "")).Select(e => e.Text));
        Assert.Equal(["Erledigter Garten"], (await log.SearchAsync(userId, "garten", "done")).Select(e => e.Text));
        Assert.Equal(["Archivierter Garten"], (await log.SearchAsync(userId, "garten", "archived")).Select(e => e.Text));
        Assert.Equal(["100% sicher_ganz"], (await log.SearchAsync(userId, "", "quote")).Select(e => e.Text));
        Assert.Equal(["100% sicher_ganz"], (await log.SearchAsync(userId, "0% s", "")).Select(e => e.Text));
        Assert.Equal(["100% sicher_ganz"], (await log.SearchAsync(userId, "%", "")).Select(e => e.Text));
        Assert.Equal(["100% sicher_ganz"], (await log.SearchAsync(userId, "r_g", "")).Select(e => e.Text));
        Assert.Equal(6 - 1, (await log.SearchAsync(userId, null, "nonsense")).Count);
        Assert.Equal("%100\\% sicher\\_\\\\%", LogRepository.Pattern("100% sicher_\\"));

        var html = await client.GetStringAsync(new Uri("/log?q=Garten&f=", UriKind.Relative));
        Assert.Contains("Titel mit Garten", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Fremder Garten", html, StringComparison.Ordinal);
        Assert.Contains("Kein Eintrag enthält „&lt;b&gt;x“.", await client.GetStringAsync(new Uri("/log?q=%3Cb%3Ex", UriKind.Relative)), StringComparison.Ordinal);
        Assert.Contains("href=\"/log\"", await client.GetStringAsync(new Uri("/plan", UriKind.Relative)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Feedback_needs_three_taps_stays_with_the_person_and_goes_into_the_export()
    {
        var (userId, client) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync("Andere Testperson");
        var page = await client.GetAsync(new Uri("/settings", UriKind.Relative));
        var token = TokenPattern().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        Task<HttpResponseMessage> Send(params (string, string)[] fields)
            => client.PostAsync(new Uri("/settings?handler=Feedback", UriKind.Relative), new FormUrlEncodedContent([.. fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))]));

        Assert.Contains("Tipp an, was es ist, wo und wie sehr.", await (await Send(("kind", "bug"), ("area", "Heute"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("Tipp an", await (await Send(("kind", "bug"), ("area", "Mond"), ("weight", "minor"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Send(("kind", "idea"), ("area", "Coach"), ("weight", "annoying"), ("text", " Erfundene Idee " + new string('x', 3000)))).StatusCode);

        var entry = Assert.Single(await app.Factory.Services.GetRequiredService<FeedbackRepository>().RecentAsync(userId));
        Assert.Equal(("idea", "Coach", "annoying", "new"), (entry.Kind, entry.Area, entry.Weight, entry.Status));
        Assert.Equal(FeedbackRepository.MaxText, entry.Text!.Length);
        Assert.StartsWith("Erfundene Idee", entry.Text, StringComparison.Ordinal);
        Assert.Empty(await app.Factory.Services.GetRequiredService<FeedbackRepository>().RecentAsync(stranger));
        Assert.Contains("Idee · Coach", await client.GetStringAsync(new Uri("/settings", UriKind.Relative)), StringComparison.Ordinal);
        Assert.Contains("feedback", SettingsRepository.ExportTables);
    }
}
