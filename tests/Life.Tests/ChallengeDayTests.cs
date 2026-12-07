using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Data;
using Life.Web.Seasons;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

[Collection("app")]
public sealed partial class ChallengeDayTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private ChallengeRepository Challenges => Service<ChallengeRepository>();

    private SeasonRepository Seasons => Service<SeasonRepository>();

    private DateOnly Today => Service<BerlinClock>().Today;

    private static IReadOnlyList<LifeTask> Tasks(int done) => [.. LifeTaskRules.Areas.Select((a, i) => new LifeTask(a.Code, "Erfundene Aufgabe", i < done))];

    [Fact]
    public void Rules_for_life_tasks_the_day_and_the_overview()
    {
        Assert.Equal(["body", "people", "rest", "money", "time"], LifeTaskRules.Areas.Select(a => a.Code));
        var first = LifeTaskRules.FallbackFor(1);
        Assert.Equal("30 Liegestütze in drei Sätzen", first["body"]);
        Assert.Equal(first["body"], LifeTaskRules.FallbackFor(6)["body"]);
        Assert.Equal(first["body"], LifeTaskRules.FallbackFor(0)["body"]);
        Assert.NotEqual(first["money"], LifeTaskRules.FallbackFor(2)["money"]);
        Assert.All(Enumerable.Range(1, 5).SelectMany(n => LifeTaskRules.FallbackFor(n).Values), text => Assert.InRange(text.Length, LifeTaskRules.MinText, LifeTaskRules.MaxText));

        Assert.Equal(first, LifeTaskRules.Check(null, 1));
        var checkedTasks = LifeTaskRules.Check(new JsonObject
        {
            ["body"] = "  20 Kniebeugen\n vor dem Duschen ",
            ["people"] = "kurz",
            ["rest"] = new string('x', 91),
            ["money"] = "Einen Bon in [Ort 2] festhalten",
            ["time"] = 15,
            ["garden"] = "Unbekannter Bereich fällt weg",
        }, 1);
        Assert.Equal("20 Kniebeugen vor dem Duschen", checkedTasks["body"]);
        Assert.Equal(first["people"], checkedTasks["people"]);
        Assert.Equal(first["rest"], checkedTasks["rest"]);
        Assert.Equal(first["money"], checkedTasks["money"]);
        Assert.Equal(first["time"], checkedTasks["time"]);
        Assert.Equal(5, checkedTasks.Count);

        Assert.Equal(["appointments", "family"], LifeTaskRules.CheckBrakes(["family", "erfunden", "appointments", "family"]));
        Assert.Empty(LifeTaskRules.CheckBrakes(null));

        var prompt = LifeTaskRules.Prompt(12, 30, "Sonntag", ["10 Minuten spazieren"]);
        Assert.Contains("an Tag 12 von 30", prompt, StringComparison.Ordinal);
        Assert.Contains("heute (Sonntag)", prompt, StringComparison.Ordinal);
        Assert.Contains("Nicht wiederholen, das gab es zuletzt:\n- 10 Minuten spazieren", prompt, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b20\d\d\b|\d{1,2}\.\d{1,2}\.", prompt);
        Assert.DoesNotContain("Nicht wiederholen", LifeTaskRules.Prompt(1, 30, "Montag", []), StringComparison.Ordinal);

        var start = new DateOnly(2026, 12, 7);
        var (write, run) = (new Standard(Guid.NewGuid(), "Schreiben", "check"), new Standard(Guid.NewGuid(), "Laufen", "check"));
        var challenge = new Challenge(Guid.NewGuid(), "Dreißig Tage", start, 30, 3, [write, run], [], new Dictionary<(Guid, DateOnly), int>
        {
            [(write.Id, start)] = 2, [(run.Id, start)] = 2,
            [(write.Id, start.AddDays(1))] = 2, [(run.Id, start.AddDays(1))] = 2,
            [(write.Id, start.AddDays(2))] = 1,
        })
        {
            Life = new Dictionary<DateOnly, IReadOnlyList<LifeTask>> { [start] = Tasks(5), [start.AddDays(1)] = Tasks(4), [start.AddDays(2)] = Tasks(5).Take(4).ToList() },
            Closed = new Dictionary<DateOnly, DayClose>
            {
                [start] = new("Lief", ["nothing"]),
                [start.AddDays(1)] = new("", ["family", "appointments"]),
                [start.AddDays(2)] = new("", ["family"]),
            },
        };
        Assert.Equal(new DayRating(100, true, true), ChallengeRules.RateDay(challenge, start));
        // Full standards, but one life task open: the day does not count.
        Assert.Equal(new DayRating(100, false, false), ChallengeRules.RateDay(challenge, start.AddDays(1)));
        Assert.Equal(["1 Leben-Aufgabe"], ChallengeRules.Missing(challenge, start.AddDays(1)));
        // An incomplete prescription counts as none.
        Assert.Equal(5, ChallengeRules.LifeOpen(challenge, start.AddDays(2)));
        Assert.Equal(["Laufen", "5 Leben-Aufgaben"], ChallengeRules.Missing(challenge, start.AddDays(2)));
        Assert.Equal(5, ChallengeRules.LifeOpen(challenge, start.AddDays(3)));
        Assert.Empty(ChallengeRules.Missing(challenge, start));

        var overview = ChallengeRules.Overview(challenge, start.AddDays(2));
        Assert.Equal((1, 1, 2, 13), (overview.Counted, overview.Full, overview.Past, overview.LifeDone));
        Assert.Equal([("Schreiben", 3), ("Laufen", 2), ("Leben 5 von 5", 1)], overview.Quotas);
        Assert.Equal([("Familie", 2), ("Nichts", 1), ("Termine", 1)], overview.Brakes);
        Assert.Equal(["full", "missed", "today", "open"], ChallengeRules.Grid(challenge, start.AddDays(2)).Take(4).Select(c => c.State));
    }

    [Fact]
    public void Rules_for_claudes_routine_suggestions()
    {
        var goal = new SeasonGoal(Guid.NewGuid(), "body", "Zwölf Läufe", 12, 0, "Keine Lust", "", [new Routine(Guid.NewGuid(), "Dienstag früh laufen", "calendar", null)]);
        var prompt = SeasonRules.SuggestionPrompt(goal);
        Assert.Contains("Ziel (Körper): Zwölf Läufe | Hindernis: Keine Lust", prompt, StringComparison.Ordinal);
        Assert.Contains("- Dienstag früh laufen", prompt, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b20\d\d\b", prompt);

        var suggestion = SeasonRules.CheckSuggestion(new JsonObject
        {
            ["routines"] = new JsonArray("  Donnerstag früh\n laufen ", "dienstag früh laufen", "ab", 7, "Sonntag <lang> laufen", "Samstag locker laufen", "Donnerstag früh laufen", "Montag dehnen", "Freitag Rad fahren"),
            ["then"] = "Dann laufe ich nur zehn Minuten.",
        }, goal)!;
        Assert.Equal("", SeasonRules.CheckSuggestion(new JsonObject { ["routines"] = new JsonArray("Montag dehnen"), ["then"] = "gehe ich in [Ort 1]" }, goal)!.Then);
        Assert.Equal(["Donnerstag früh laufen", "Samstag locker laufen", "Montag dehnen"], suggestion.Routines);
        Assert.Equal("laufe ich nur zehn Minuten.", suggestion.Then);
        Assert.Null(SeasonRules.CheckSuggestion(null, goal));
        Assert.Null(SeasonRules.CheckSuggestion(new JsonObject { ["routines"] = "keine Liste", ["then"] = 5 }, goal));
        Assert.Equal("", SeasonRules.CheckSuggestion(new JsonObject { ["routines"] = new JsonArray("Montag dehnen") }, goal)!.Then);
    }

    [Fact]
    public async Task Claude_prescribes_five_life_tasks_once_per_challenge_day_and_fixed_ones_step_in()
    {
        var (userId, _) = await app.SignedInAsync();
        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        var today = Today;
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, 'Beispielstadt', 'place', 'manual')", new { UserId = userId }, transaction));
        var calls = 0;
        var seen = "";
        app.Claude.Answer = prompt =>
        {
            calls++;
            seen = prompt;
            return new JsonObject { ["body"] = "10 Minuten um den See in [Ort 1] gehen", ["people"] = "x", ["rest"] = "5 Minuten Stille am See in Beispielstadt", ["money"] = "Einen Bon von heute festhalten", ["time"] = "Morgen den ersten Termin prüfen" };
        };

        // Without a challenge, and before its first day, nothing is prescribed and nothing is asked.
        await Challenges.PrescribeAsync(userId);
        await Challenges.StartAsync(strangerId, "Die der anderen", 30, today.AddDays(1), ["Lesen"]);
        await Challenges.PrescribeAsync(strangerId);
        Assert.Equal(0, calls);
        Assert.Empty((await Challenges.OpenAsync(strangerId))!.Life);
        Assert.False(await Challenges.TickLifeAsync(strangerId, "body", true));
        Assert.False(await Challenges.CloseDayAsync(strangerId, "Noch nicht dran", ["family"]));

        await Challenges.StartAsync(userId, "Dreißig Tage Beispielstadt", 30, today, ["Schreiben"]);
        await Challenges.PrescribeAsync(userId);
        Assert.Equal(1, calls);
        Assert.Contains("an Tag 1 von 30", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Beispielstadt", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Nicht wiederholen", seen, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b20\d\d\b|\d{1,2}\.\d{1,2}\.", seen);
        var life = (await Challenges.OpenAsync(userId))!.Life[today];
        Assert.Equal(["body", "people", "rest", "money", "time"], life.Select(t => t.Area));
        // A placeholder that was never given out is refused; a useless answer too. The fixed task for exactly that area steps in.
        Assert.Equal(LifeTaskRules.FallbackFor(1)["body"], life[0].Text);
        Assert.Equal(LifeTaskRules.FallbackFor(1)["people"], life[1].Text);
        Assert.Equal("5 Minuten Stille am See in Beispielstadt", life[2].Text);
        Assert.All(life, t => Assert.False(t.Done));

        // The prescription stands: a second look asks nobody and changes nothing.
        app.Claude.Answer = _ => throw new InvalidOperationException("must not be called");
        await Challenges.PrescribeAsync(userId);
        Assert.Equal("5 Minuten Stille am See in Beispielstadt", (await Challenges.OpenAsync(userId))!.Life[today][2].Text);

        Assert.True(await Challenges.TickLifeAsync(userId, "body", true));
        Assert.True(await Challenges.TickLifeAsync(userId, "rest", true));
        Assert.True(await Challenges.TickLifeAsync(userId, "rest", false));
        Assert.False(await Challenges.TickLifeAsync(userId, "garden", true));
        Assert.False(await Challenges.TickLifeAsync(strangerId, "body", false));
        var challenge = (await Challenges.OpenAsync(userId))!;
        Assert.Equal([true, false, false, false, false], challenge.Life[today].Select(t => t.Done));
        Assert.Equal(4, ChallengeRules.LifeOpen(challenge, today));

        Assert.True(await Challenges.CloseDayAsync(userId, "  Zäh,\n aber gemacht ", ["family", "erfunden", "appointments"]));
        Assert.True(await Challenges.CloseDayAsync(userId, "Zäh, aber gemacht", ["family"]));
        Assert.Equal(new DayClose("Zäh, aber gemacht", ["family"]).Note, (await Challenges.OpenAsync(userId))!.Closed[today].Note);
        Assert.Equal(["family"], (await Challenges.OpenAsync(userId))!.Closed[today].Brakes);
        Assert.Empty((await Challenges.OpenAsync(strangerId))!.Closed);

        var start = app.Clock.Now;
        try
        {
            // The next day: Claude is down, the fixed tasks for day two stand, and yesterday's tasks would have gone into the prompt.
            app.Clock.Now = start.AddDays(1);
            var asked = "";
            app.Claude.Answer = prompt =>
            {
                asked = prompt;
                throw new HttpRequestException("internal 529");
            };
            Assert.False(await Challenges.TickLifeAsync(userId, "rest", true));
            await Challenges.PrescribeAsync(userId);
            Assert.Contains("an Tag 2 von 30", asked, StringComparison.Ordinal);
            Assert.Contains("- 5 Minuten Stille am See in [Ort 1]", asked, StringComparison.Ordinal);
            Assert.DoesNotContain("Beispielstadt", asked, StringComparison.Ordinal);
            challenge = (await Challenges.OpenAsync(userId))!;
            Assert.Equal(LifeTaskRules.FallbackFor(2).Values, challenge.Life[today.AddDays(1)].Select(t => t.Text));
            Assert.True(challenge.Life[today][0].Done);

            // A joker set for today after the morning's prescription: the tasks stay stored but cannot be ticked any more.
            var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
            var nine = today.AddDays(1).ToDateTime(new TimeOnly(9, 0));
            app.Clock.Now = new DateTimeOffset(nine, berlin.GetUtcOffset(nine));
            Assert.True(await Challenges.TickLifeAsync(userId, "body", true));
            Assert.True(await Challenges.JokerAsync(userId, today.AddDays(1), true));
            Assert.False(await Challenges.TickLifeAsync(userId, "people", true));
            Assert.False(await Challenges.CloseDayAsync(userId, "Joker heute", []));
            Assert.True(await Challenges.JokerAsync(userId, today.AddDays(1), false));
            Assert.True(await Challenges.TickLifeAsync(userId, "people", true));

            // On a joker day nothing is prescribed or ticked.
            await Challenges.JokerAsync(userId, today.AddDays(2), true);
            app.Clock.Now = start.AddDays(2);
            asked = "";
            await Challenges.PrescribeAsync(userId);
            Assert.Equal("", asked);
            Assert.False((await Challenges.OpenAsync(userId))!.Life.ContainsKey(today.AddDays(2)));
            Assert.False(await Challenges.CloseDayAsync(userId, "Joker", []));
        }
        finally
        {
            app.Clock.Now = start;
            app.Claude.Answer = _ => [];
        }
    }

    [Fact]
    public async Task The_evening_closes_the_challenge_day_and_claude_only_suggests_routines()
    {
        var (userId, client) = await app.SignedInAsync();
        app.Claude.Answer = _ => [];
        var today = Today;
        var page = await client.GetAsync("/evening");
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var html = await page.Content.ReadAsStringAsync();
        var token = TokenPattern().Match(html).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string url, params (string Key, string Value)[] fields)
            => client.PostAsync(url, new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token)).Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));

        // Without a challenge the evening does not ask about it.
        Assert.DoesNotContain("Was hat gebremst?", html, StringComparison.Ordinal);
        await PostAsync("/evening", ("day", "3"), ("note", "Ohne Challenge"), ("brakes", "family"));

        await Challenges.StartAsync(userId, "Dreißig Tage", 30, today, ["Schreiben"]);
        html = await client.GetStringAsync("/evening");
        Assert.Contains("Dreißig Tage · heute 0 %", html, StringComparison.Ordinal);
        Assert.Contains("Fehlt noch: Schreiben, 5 Leben-Aufgaben.", html, StringComparison.Ordinal);
        Assert.Contains("Was hat gebremst?", html, StringComparison.Ordinal);

        // A missing answer keeps what was typed and closes nothing.
        var refused = await (await PostAsync("/evening", ("note", "Zäh, aber gemacht"), ("brakes", "family"))).Content.ReadAsStringAsync();
        Assert.Contains("value=\"Zäh, aber gemacht\"", refused, StringComparison.Ordinal);
        Assert.Matches("name=\"brakes\" value=\"family\" checked", refused);
        Assert.Empty((await Challenges.OpenAsync(userId))!.Closed);

        await PostAsync("/evening", ("day", "3"), ("note", "Zäh, aber gemacht"), ("brakes", "family"), ("brakes", "energy"), ("brakes", "erfunden"));
        var close = (await Challenges.OpenAsync(userId))!.Closed[today];
        Assert.Equal("Zäh, aber gemacht", close.Note);
        Assert.Equal(["energy", "family"], close.Brakes);
        html = await client.GetStringAsync("/evening");
        Assert.Contains("value=\"Zäh, aber gemacht\"", html, StringComparison.Ordinal);
        Assert.Contains("Gebremst hat: Energie (1), Familie (1)", await client.GetStringAsync("/challenge"), StringComparison.Ordinal);

        // Routines: Claude suggests, nothing is saved until the person takes one over.
        var seasonId = await Seasons.StartAsync(userId, SeasonRules.Monday(today), "");
        var goalId = (await Seasons.AddGoalAsync(userId, seasonId, "body", "Zwölf Läufe", 12))!.Value;
        var goalUrl = "/goal/" + goalId;
        Assert.Contains("Vorschlag von Claude", await client.GetStringAsync(goalUrl), StringComparison.Ordinal);
        Assert.Contains("Dafür gibt es gerade keinen Vorschlag.", await (await PostAsync(goalUrl + "?handler=Suggest")).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var seen = "";
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            return new JsonObject { ["routines"] = new JsonArray("Dienstag früh laufen", "Donnerstag früh laufen", "Sonntag lang <b>laufen"), ["then"] = "laufe ich nur zehn Minuten" };
        };
        try
        {
            html = await (await PostAsync(goalUrl + "?handler=Suggest")).Content.ReadAsStringAsync();
            Assert.Contains("Ziel (Körper): Zwölf Läufe", seen, StringComparison.Ordinal);
            Assert.Contains("name=\"title\" value=\"Dienstag früh laufen\"", html, StringComparison.Ordinal);
            Assert.Contains("name=\"title\" value=\"Donnerstag früh laufen\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("Sonntag lang", html, StringComparison.Ordinal);
            Assert.Contains("value=\"laufe ich nur zehn Minuten\"", html, StringComparison.Ordinal);
            Assert.Contains("Er gilt erst, wenn du speicherst.", html, StringComparison.Ordinal);
            var goal = (await Seasons.CurrentAsync(userId))!.Goals[0];
            Assert.Empty(goal.Routines);
            Assert.Equal("", goal.ThenText);

            await PostAsync(goalUrl + "?handler=Routine", ("title", "Dienstag früh laufen"), ("kind", "calendar"));
            Assert.Equal(["Dienstag früh laufen"], (await Seasons.CurrentAsync(userId))!.Goals[0].Routines.Select(r => r.Title));
            // The next suggestion knows what the goal already has.
            await PostAsync(goalUrl + "?handler=Suggest");
            Assert.Contains("nicht wiederholen:\n- Dienstag früh laufen", seen, StringComparison.Ordinal);

            var (strangerId, _) = await app.SignedInAsync("Fremde Person");
            seen = "";
            Assert.Null(await Seasons.SuggestRoutinesAsync(strangerId, goalId));
            Assert.Equal("", seen);
        }
        finally
        {
            app.Claude.Answer = _ => [];
        }
    }
}
