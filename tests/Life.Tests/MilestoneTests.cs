using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Bearings;
using Life.Web.Coach;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Rest;
using Life.Web.Seasons;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>Milestones of the compass, the first projects and the coach's season goals. Invented people and data only.</summary>
[Collection("app")]
public sealed partial class MilestoneTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>()
        where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private static MilestoneTotals Zero => new(0, 0, 0, 0, null, 0, 0, 0, 1, 0);

    [Fact]
    public void Each_milestone_has_its_own_threshold_and_none_is_taken_back()
    {
        Assert.Empty(MilestoneRules.NewlyReached(new HashSet<string>(), Zero));
        Assert.Equal(13, MilestoneRules.All.Count);
        Assert.Equal(MilestoneRules.All.Count, MilestoneRules.All.Select(m => m.Code).Distinct().Count());
        void Only(MilestoneTotals totals, params string[] codes) => Assert.Equal(codes, MilestoneRules.NewlyReached(new HashSet<string>(), totals));
        Only(Zero with { Strength = 1 }, "kraft1");
        Only(Zero with { Strength = 10 }, "kraft1", "kraft10");
        Only(Zero with { Strength = 49 }, "kraft1", "kraft10");
        Only(Zero with { BestProteinWeek = 5 }, "protein");
        Only(Zero with { BestProteinWeek = 4 });
        Only(Zero with { RestMinutes = 99 });
        Only(Zero with { RestMinutes = 1000 }, "ruhe100", "ruhe1000");
        Only(Zero with { Evenings = 30 }, "abend30");
        Only(Zero with { BestWho = 60 });
        Only(Zero with { BestWho = 64 }, "who60");
        Only(Zero with { LeverDone = 25 }, "engpass25");
        Only(Zero with { WeekCheckins = 4 }, "bogen4");
        Only(Zero with { WeeksPotsWithin = 1 }, "toepfe");
        Only(Zero with { MoneyStep = 3 });
        Only(Zero with { MoneyStep = 4 }, "notgroschen");
        Only(Zero with { WeeksAllClosed = 1 }, "perfekt");
        Assert.Equal(["kraft10"], MilestoneRules.NewlyReached(new HashSet<string> { "kraft1" }, Zero with { Strength = 12 }));
    }

    [Fact]
    public async Task The_compass_page_stores_a_milestone_on_the_day_it_is_first_seen()
    {
        var (userId, client) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync("Andere Testperson");
        for (var i = 0; i < 4; i++)
        {
            Assert.True(await Service<RestRepository>().LogAsync(userId, "silence", 1800));
        }

        var html = await client.GetStringAsync(new Uri("/rings", UriKind.Relative));
        Assert.Contains("Neuer Meilenstein: 100 Minuten Ruhe", html, StringComparison.Ordinal);
        Assert.Contains("Meilensteine · 1 von 13", html, StringComparison.Ordinal);
        Assert.Contains("Zusammen 1.000 Minuten", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Neuer Meilenstein", await client.GetStringAsync(new Uri("/rings", UriKind.Relative)), StringComparison.Ordinal);

        var rows = await Service<Database>().AsUserAsync(stranger, (connection, transaction) => connection.ExecuteScalarAsync<long>("select count(*) from milestones", transaction: transaction));
        Assert.Equal(0, rows);
        var mine = await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<DateTime>("select reached_on from milestones where code = 'ruhe100'", transaction: transaction));
        Assert.Equal(Service<Life.Web.Security.BerlinClock>().Today, DateOnly.FromDateTime(mine));

        // Once reached it stays, even when the minutes go away.
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync("delete from rest_sessions", transaction: transaction));
        Assert.Contains("Meilensteine · 1 von 13", await client.GetStringAsync(new Uri("/rings", UriKind.Relative)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task First_projects_come_from_items_and_the_challenge_and_Claude_picks_at_most_three()
    {
        var (userId, client) = await app.SignedInAsync();
        var suggestions = Service<ProjectSuggestions>();
        async Task<Guid> Item(string title, int leverage) => await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<Guid>(
            "insert into items (user_id, text, title, status, category, leverage, next_step) values (@UserId, @Title, @Title, 'sorted', 'project', @Leverage, 'Erster Schritt') returning id",
            new { UserId = userId, Title = title, Leverage = (short)leverage }, transaction));
        var garden = await Item("Erfundener Garten", 3);
        await Item("Erfundenes Buch", 1);
        await Item("Erfundener Keller", 2);
        await Item("Erfundener Podcast", 0);
        var candidates = await suggestions.CandidatesAsync(userId);
        Assert.Equal(["Erfundener Garten", "Erfundener Keller", "Erfundenes Buch", "Erfundener Podcast"], candidates.Select(c => c.Title));

        Assert.Equal([2, 0], ProjectSuggestions.Places(JsonNode.Parse("[2, 0, 2, 9, -1, \"1\", 1.5]"), 4));
        Assert.Equal([3, 2, 1], ProjectSuggestions.Places(JsonNode.Parse("[3, 2, 1, 0]"), 4));
        app.Claude.Answer = _ => JsonNode.Parse("""{"drei":[1, 0]}""")!.AsObject();
        Assert.Equal([1, 0], await suggestions.PickAsync(userId, candidates));
        app.Claude.Answer = _ => throw new Life.Web.Claude.ClaudeUnavailableException("weg");
        Assert.Equal([0, 1, 2], await suggestions.PickAsync(userId, candidates));
        app.Claude.Answer = _ => [];

        var page = await client.GetAsync(new Uri("/projects", UriKind.Relative));
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Zum Anfangen", html, StringComparison.Ordinal);
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(html).Groups[1].Value;
        FormUrlEncodedContent Form(params (string, string)[] fields) => new([.. fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))]);
        Assert.Contains("Wähl eins bis drei.", await (await client.PostAsync(new Uri("/projects?handler=Adopt", UriKind.Relative), Form(("place", "0"), ("place", "1"), ("place", "2"), ("place", "3")))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("Wähl eins bis drei.", await (await client.PostAsync(new Uri("/projects?handler=Adopt", UriKind.Relative), Form(("place", "7")))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(new Uri("/projects?handler=Adopt", UriKind.Relative), Form(("place", "0"), ("place", "1")))).StatusCode);

        var projects = await Service<ProjectRepository>().ListAsync(userId);
        Assert.Equal(["Erfundener Garten", "Erfundener Keller"], projects.Select(p => p.Name).Order());
        Assert.All(projects, p => Assert.Equal(("active", "Erster Schritt"), (p.Status, p.NextStep)));
        var hung = await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<Guid?>("select project_id from items where id = @Id", new { Id = garden }, transaction));
        Assert.Equal(projects.Single(p => p.Name == "Erfundener Garten").Id, hung);

        // With projects the offer is gone.
        Assert.Empty(await suggestions.CandidatesAsync(userId));
        Assert.DoesNotContain("Zum Anfangen", await client.GetStringAsync(new Uri("/projects", UriKind.Relative)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_coach_proposes_season_goals_and_the_person_takes_them_on_the_season_page()
    {
        var (userId, client) = await app.SignedInAsync();
        var context = new ActionContext(0, [], [], new Dictionary<string, string>());
        var ideas = Assert.IsType<SeasonIdeas>(Assert.Single(CoachRules.CheckActions(JsonNode.Parse("""
            [{"art":"saison_vorschlag","ziele":[{"bereich":"body","text":"Dreimal Kraft pro Woche"},{"bereich":"body","text":"Doppelt"},{"bereich":"moon","text":"Fremd"},{"bereich":"people","text":"ok"},{"bereich":"money","text":"Rücklage aufbauen"}]}]
            """), context)));
        Assert.Equal([("body", "Dreimal Kraft pro Woche"), ("money", "Rücklage aufbauen")], ideas.Ideas);
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(JsonNode.Parse("""[{"art":"saison_vorschlag","ziele":[{"bereich":"body","text":"Kraft"}]}]"""), context with { SeasonRunning = true })));

        app.Claude.Answer = _ => JsonNode.Parse("""{"text":"Zwei Ziele für die nächste Saison.","aktionen":[{"art":"saison_vorschlag","ziele":[{"bereich":"body","text":"Dreimal Kraft pro Woche"},{"bereich":"people","text":"Jeden Sonntag Familienzeit"}]}]}""")!.AsObject();
        await Service<CoachRepository>().ChatAsync(userId, "Was nehme ich mir für die nächste Saison vor?", false);
        app.Claude.Answer = _ => [];
        Assert.Equal("✓ 2 Ziele liegen auf der Saison-Seite bereit: Leben → Saison.", (await Service<CoachRepository>().ViewAsync(userId)).Messages[^1].Text);

        var page = await client.GetAsync(new Uri("/season", UriKind.Relative));
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Vorschläge des Coachs", html, StringComparison.Ordinal);
        Assert.Contains("Jeden Sonntag Familienzeit", html, StringComparison.Ordinal);

        var monday = SeasonRules.StartChoices(Service<Life.Web.Security.BerlinClock>().Today)[0];
        var seasonId = await Service<SeasonRepository>().StartAsync(userId, monday, "");
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(html).Groups[1].Value;
        FormUrlEncodedContent Form(params (string, string)[] fields) => new([.. fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))]);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(new Uri("/season?handler=Goal", UriKind.Relative), Form(("seasonId", seasonId.ToString()), ("area", "body"), ("title", "Dreimal Kraft pro Woche")))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(new Uri("/season?handler=DropIdea", UriKind.Relative), Form(("area", "people")))).StatusCode);
        Assert.Empty(await Service<CoachRepository>().SeasonIdeasAsync(userId));
        Assert.Equal(["Dreimal Kraft pro Woche"], (await Service<SeasonRepository>().CurrentAsync(userId))!.Goals.Select(g => g.Title));
        Assert.DoesNotContain("Vorschläge des Coachs", await client.GetStringAsync(new Uri("/season", UriKind.Relative)), StringComparison.Ordinal);
    }
}
