using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Compass;
using Life.Web.Data;
using Life.Web.Items;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

[Collection("app")]
public sealed partial class CompassTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private CompassRepository Compass => Service<CompassRepository>();

    [Fact]
    public void Rules_for_lifeline_and_onboarding()
    {
        Assert.Equal(["twenty", "five", "year", "season", "week"], LifelineRules.Levels.Select(l => l.Code));
        var line = LifelineRules.From([("week", "  Montag \n anfangen ", ""), ("decade", "gibt es nicht", ""), ("twenty", new string('x', 500), new string('y', 500))]);
        Assert.Equal(5, line.Count);
        Assert.Equal("Montag anfangen", line[4].Goal);
        Assert.Equal((300, 200), (line[0].Goal.Length, line[0].Work.Length));
        Assert.Null(LifelineRules.CheckSuggestion(" a "));
        Assert.Equal("Die Rücklage reicht.", LifelineRules.CheckSuggestion("Die Rücklage\u0007 reicht."));

        var today = new DateOnly(2026, 12, 6);
        Assert.Equal("new", CompassRules.OnboardingDue(null, today));
        Assert.Null(CompassRules.OnboardingDue(today.AddDays(-364), today));
        Assert.Equal("yearly", CompassRules.OnboardingDue(today.AddDays(-365), today));
        Assert.Equal("Körper: zu wenig Schlaf", CompassRules.BottleneckLine("body", "zu wenig Schlaf"));
        Assert.Equal("Geld", CompassRules.BottleneckLine("money", ""));
    }

    [Fact]
    public async Task Claude_suggests_a_level_only_from_the_levels_above_and_nothing_is_saved_until_the_person_saves()
    {
        var (userId, _) = await app.SignedInAsync();
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, 'Beispielstadt', 'place', 'manual')", new { UserId = userId }, transaction));
        var calls = 0;
        var seen = "";
        app.Claude.Answer = prompt =>
        {
            calls++;
            seen = prompt;
            return new JsonObject { ["goal"] = "Das Haus in [Ort 1] ist bezahlt.", ["other"] = "wird ignoriert" };
        };

        // Without a goal above there is no suggestion and no call.
        Assert.Null(await Compass.SuggestAsync(userId, "twenty"));
        Assert.Null(await Compass.SuggestAsync(userId, "five"));
        Assert.Null(await Compass.SuggestAsync(userId, "decade"));
        Assert.Equal(0, calls);

        Assert.True(await Compass.SaveLevelAsync(userId, "twenty", "Wir leben am Meer bei Beispielstadt.", "Ich arbeite drei Tage die Woche."));
        Assert.True(await Compass.SaveLevelAsync(userId, "week", "Das steht unter der Stufe und geht nicht mit.", ""));
        Assert.False(await Compass.SaveLevelAsync(userId, "decade", "x", ""));

        Assert.Equal("Das Haus in Beispielstadt ist bezahlt.", await Compass.SuggestAsync(userId, "five"));
        Assert.Contains("- 20 Jahre: Wir leben am Meer bei [Ort 1]. (Arbeit: Ich arbeite drei Tage die Woche.)", seen, StringComparison.Ordinal);
        Assert.Contains("Stufe „5 Jahre“", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Beispielstadt", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("unter der Stufe", seen, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b20\d\d\b", seen);
        Assert.Equal("", (await Compass.LifelineAsync(userId))[1].Goal);

        // A failed call or a useless answer is simply no suggestion.
        app.Claude.Answer = _ => throw new HttpRequestException("internal 529");
        Assert.Null(await Compass.SuggestAsync(userId, "five"));
        app.Claude.Answer = _ => new JsonObject { ["goal"] = 42 };
        Assert.Null(await Compass.SuggestAsync(userId, "five"));

        // An empty goal clears a level.
        Assert.True(await Compass.SaveLevelAsync(userId, "week", "", ""));
        Assert.Equal("", (await Compass.LifelineAsync(userId))[4].Goal);
    }

    [Fact]
    public async Task The_sort_run_learns_what_counts_but_never_the_ratings()
    {
        var (userId, _) = await app.SignedInAsync();
        Assert.Equal(2, await Compass.SaveRatingsAsync(userId, new Dictionary<string, int> { ["body"] = 4, ["money"] = 8, ["rest"] = 7, ["work"] = 10, ["nonsense"] = 2 }));
        await Compass.SaveBottleneckAsync(userId, "body", "  zu wenig \n Schlaf ");
        await Compass.SaveLevelAsync(userId, "twenty", "Bleibt bei mir", "");
        await Compass.SaveLevelAsync(userId, "season", "Zehn Kilometer am Stück laufen", "");
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into items (user_id, text, status, category, pile) values (@UserId, 'Laufschuhe kaufen', 'sorted', 'task', 'week')", new { UserId = userId }, transaction));

        var state = await Compass.StateAsync(userId);
        Assert.Equal(new Dictionary<string, int> { ["body"] = 4, ["money"] = 8 }, state.Ratings.OrderBy(r => r.Key).ToDictionary());
        Assert.Equal(("body", "zu wenig Schlaf"), (state.BottleneckArea, state.BottleneckText));

        var seen = "";
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            return [];
        };
        await Service<PileSorter>().RunAsync(userId, SortMode.Day);
        Assert.Contains("Was gerade zählt (vom Menschen selbst):\nEngpass: Körper: zu wenig Schlaf\nZiel Saison: Zehn Kilometer am Stück laufen", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Bleibt bei mir", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Sehr schwach", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Schwach", seen, StringComparison.Ordinal);

        // An unknown area clears the bottleneck.
        await Compass.SaveBottleneckAsync(userId, "everything", "egal");
        Assert.Equal((null, ""), ((await Compass.StateAsync(userId)).BottleneckArea, (await Compass.StateAsync(userId)).BottleneckText));
        await Service<PileSorter>().RunAsync(userId, SortMode.Day);
        Assert.DoesNotContain("Engpass:", seen, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Onboarding_runs_by_tapping_steps_and_the_pages_stay_closed_to_others()
    {
        var (userId, client) = await app.SignedInAsync();
        Assert.Contains("href=\"/onboarding\">Life einrichten</a>", await client.GetStringAsync("/"), StringComparison.Ordinal);
        var page = await client.GetAsync("/onboarding");
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("7 offen", html, StringComparison.Ordinal);
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(html).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string url, params (string Key, string Value)[] fields)
            => client.PostAsync(url, new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token)).ToDictionary(f => f.Key, f => f.Value)));

        var saved = await PostAsync("/lifeline/twenty?handler=Save&from=onboarding", ("goal", "Wir leben am Meer."), ("work", ""));
        Assert.Equal("/onboarding", saved.Headers.Location?.OriginalString);
        // The way back is one of two fixed places, whatever the address says.
        var foreign = await PostAsync("/lifeline/five?handler=Save&from=https://evil.example", ("goal", "Das Haus ist bezahlt."), ("work", ""));
        Assert.Equal("/leben", foreign.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/lifeline/decade")).StatusCode);

        app.Claude.Answer = _ => new JsonObject { ["goal"] = "Die Rücklage reicht für zwölf Monate." };
        var suggested = await (await PostAsync("/lifeline/year?handler=Suggest")).Content.ReadAsStringAsync();
        Assert.Contains("Die Rücklage reicht für zwölf Monate.</textarea>", suggested, StringComparison.Ordinal);
        Assert.Contains("Er gilt erst, wenn du speicherst.", suggested, StringComparison.Ordinal);
        Assert.Equal("", (await Compass.LifelineAsync(userId))[2].Goal);
        Assert.DoesNotContain("Vorschlag von Claude</button>", await client.GetStringAsync("/lifeline/twenty"), StringComparison.Ordinal);

        await PostAsync("/compass?from=onboarding", ("rating_body", "6"), ("rating_rest", "8"), ("rating_people", "8"), ("rating_money", "4"), ("rating_time", "6"), ("area", "money"), ("text", "Rücklage zu klein"));
        html = await client.GetStringAsync("/onboarding");
        Assert.Contains("4 offen", html, StringComparison.Ordinal);

        var leben = await client.GetStringAsync("/leben");
        Assert.Contains("Life einrichten", leben, StringComparison.Ordinal);
        Assert.Contains("Geld: Rücklage zu klein", leben, StringComparison.Ordinal);
        Assert.Contains("Wir leben am Meer.", leben, StringComparison.Ordinal);
        Assert.Equal("/leben", (await PostAsync("/onboarding")).Headers.Location?.OriginalString);
        Assert.DoesNotContain("Life einrichten", await client.GetStringAsync("/leben"), StringComparison.Ordinal);
        Assert.Contains("Noch nichts für heute.", await client.GetStringAsync("/"), StringComparison.Ordinal);

        var (_, stranger) = await app.SignedInAsync("Fremde Person");
        var strangersLeben = await stranger.GetStringAsync("/leben");
        Assert.DoesNotContain("Wir leben am Meer.", strangersLeben, StringComparison.Ordinal);
        Assert.DoesNotContain("Rücklage zu klein", strangersLeben, StringComparison.Ordinal);
        Assert.DoesNotContain("Wir leben am Meer.", await stranger.GetStringAsync("/lifeline/twenty"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await app.CreateClient().GetAsync("/leben")).StatusCode);
    }
}
