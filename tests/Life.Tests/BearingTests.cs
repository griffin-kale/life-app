using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Bearings;
using Life.Web.Checkins;
using Life.Web.Compass;
using Life.Web.Data;
using Life.Web.Seasons;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

[Collection("app")]
public sealed partial class BearingTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private BearingRepository Bearings => Service<BearingRepository>();

    private static Dictionary<string, IReadOnlyList<string>> Form(params (string Key, string Value)[] fields)
        => fields.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(f => f.Value)]);

    private static (string Key, string Value)[] StageOne(int value = 6)
        => [.. CompassRules.LifeAreas.Select(a => (a.Code, value.ToString(System.Globalization.CultureInfo.InvariantCulture)))];

    [Fact]
    public void Rules_check_answers_keep_ratings_out_of_the_prompt_and_check_claudes_evaluation()
    {
        Assert.Null(BearingRules.CheckAnswers(4, Form()));
        Assert.Null(BearingRules.CheckAnswers(1, Form([.. StageOne().Take(4)])));
        Assert.Null(BearingRules.CheckAnswers(1, Form([.. StageOne(7)])));
        var one = BearingRules.CheckAnswers(1, Form([.. StageOne(4), ("body_text", "Zu wenig Schlaf\n\n seit dem Umzug "), ("fremd", "x")]))!;
        Assert.Equal(5, one.Count);
        Assert.Equal("Zu wenig Schlaf\nseit dem Umzug", one["body"]!["text"]!.GetValue<string>());
        Assert.Equal(4, BearingRules.Ratings(one)["money"]);

        // The ratings never reach the prompt, only the words.
        var lines = BearingRules.AnswerLines(1, one);
        Assert.Equal(["Körper (Was hält dich gerade davon ab, dich besser zu fühlen?): Zu wenig Schlaf\nseit dem Umzug"], lines);
        var prompt = BearingRules.Prompt(1, ["Engpass: Zeit"], lines);
        Assert.Contains("STANDORT ETAPPE 1", prompt, StringComparison.Ordinal);
        Assert.Contains("Was er schon festgelegt hat:\nEngpass: Zeit", prompt, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(4|Schwach)\b", prompt.Replace("400 Zeichen", "", StringComparison.Ordinal));
        Assert.Contains("(keine freien Antworten)", BearingRules.Prompt(1, [], BearingRules.AnswerLines(1, BearingRules.CheckAnswers(1, Form(StageOne()))!)), StringComparison.Ordinal);

        var two = BearingRules.CheckAnswers(2, Form(("values", "Familie"), ("values", "Erfunden"), ("values", "Mut"), ("values", "Ruhe"), ("values", "Freiheit"), ("year_text", "Wir wohnen am Wasser.")))!;
        // More than three ticked: the first three in the order of the list stay. The page says "Höchstens 3." above the options.
        Assert.Equal(["Familie", "Freiheit", "Mut"], two["values"]!["choice"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["Welche drei Werte sollen deine Entscheidungen leiten?: Familie, Freiheit, Mut", "Es ist ein Jahr später und es lief richtig gut. Was ist anders?: Wir wohnen am Wasser."], BearingRules.AnswerLines(2, two));
        Assert.Empty(BearingRules.CheckAnswers(3, Form())!);

        var evaluation = BearingRules.CheckEvaluation(2, new JsonObject
        {
            ["summary"] = "  Er will   ankommen. ",
            ["suggestions"] = new JsonArray(
                new JsonObject { ["kind"] = "values", ["text"] = "Familie zuerst, Mut im Kleinen, Ruhe am Abend" },
                new JsonObject { ["kind"] = "season", ["text"] = "Zwölf Läufe", ["area"] = "body" },
                new JsonObject { ["kind"] = "season", ["text"] = "Ohne Bereich" },
                new JsonObject { ["kind"] = "season", ["text"] = "Falscher Bereich", ["area"] = "garden" },
                new JsonObject { ["kind"] = "focus", ["text"] = "Gehört in Etappe 1", ["area"] = "rest" },
                new JsonObject { ["kind"] = "year", ["text"] = "Wir wohnen in [Ort 1]." },
                new JsonObject { ["kind"] = "aside", ["text"] = "<b>Fett</b>" },
                new JsonObject { ["kind"] = "aside", ["text"] = "ab" },
                new JsonObject { ["kind"] = "year", ["text"] = 5 },
                new JsonObject { ["kind"] = "year", ["text"] = "Das Haus ist abbezahlt." }),
        });
        Assert.Equal("Er will ankommen.", evaluation.Summary);
        Assert.Equal(["values", "season", "year"], evaluation.Suggestions.Select(s => s.Kind));
        Assert.Equal("body", evaluation.Suggestions[1].Area);
        Assert.Null(evaluation.Suggestions[0].Area);

        var three = BearingRules.CheckEvaluation(3, new JsonObject
        {
            ["suggestions"] = new JsonArray(new JsonObject { ["kind"] = "bottleneck", ["text"] = "Zu wenig Erstgespräche: 2 statt 8 im Monat", ["area"] = "body", ["derivation"] = "Die Kette staut sich vor dem Gespräch." }),
        });
        Assert.Equal(new BearingSuggestion("bottleneck", "Zu wenig Erstgespräche: 2 statt 8 im Monat", "work", "Die Kette staut sich vor dem Gespräch."), three.Suggestions[0]);
        Assert.Equal("", three.Summary);
        var one2 = BearingRules.CheckEvaluation(1, new JsonObject { ["suggestions"] = new JsonArray(new JsonObject { ["kind"] = "focus", ["text"] = "Arbeit zählt hier nicht", ["area"] = "work" }) });
        Assert.Empty(one2.Suggestions);
        var many = new JsonArray([.. Enumerable.Range(0, 9).Select(i => (JsonNode)new JsonObject { ["kind"] = "aside", ["text"] = $"Liegen lassen {i}" })]);
        Assert.Equal(BearingRules.MaxSuggestions, BearingRules.CheckEvaluation(2, new JsonObject { ["suggestions"] = many }).Suggestions.Count);
        Assert.Empty(BearingRules.CheckEvaluation(2, null).Suggestions);

        Assert.Equal(1, BearingRules.NextStage(new HashSet<int>()));
        Assert.Equal(3, BearingRules.NextStage(new HashSet<int> { 1, 2 }));
        Assert.Equal(2, BearingRules.NextStage(new HashSet<int> { 1, 3 }));
        Assert.Null(BearingRules.NextStage(new HashSet<int> { 1, 2, 3 }));
    }

    [Fact]
    public void Rules_for_the_rings()
    {
        Assert.Null(RingRules.Ring([]));
        Assert.Null(RingRules.Ring([new RingPart("Ohne Ziel", 3, 0)]));
        Assert.Equal(0.75, RingRules.Ring([new RingPart("a", 20, 10), new RingPart("b", 1, 2), new RingPart("c", 5, 0)]));
        Assert.Equal(0, RingRules.Ring([new RingPart("a", -3, 10)]));

        Assert.Equal(new Level(1, 0, 100, 0), RingRules.LevelFor(-5));
        Assert.Equal(2, RingRules.LevelFor(100).Number);
        Assert.Equal((2, 399, 1), (RingRules.LevelFor(399).Number, RingRules.LevelFor(399).Points, RingRules.LevelFor(399).ToNext));
        Assert.Equal(3, RingRules.LevelFor(400).Number);

        var empty = RingRules.Parts(new WeekData(0, 0, 0, 0, 0, new Dictionary<string, (int, int)>()), 0);
        Assert.Empty(empty["body"]);
        Assert.Empty(empty["money"]);
        Assert.Equal(["Erledigte Aufgaben"], empty["time"].Select(p => p.Name));
        var week = RingRules.For(new DateOnly(2026, 12, 7), new WeekData(5, 3, 150, 5, 2, new Dictionary<string, (int, int)> { ["body"] = (7, 7), ["time"] = (7, 0) }), 4, new Dictionary<string, int?> { ["time"] = 3 });
        Assert.Equal(["Erledigte Aufgaben", "Fokus für die Projekte", "Leben-Aufgaben"], week.Parts["time"].Select(p => p.Name));
        Assert.Equal("2,5 von 4 h", RingRules.PartLine(week.Parts["time"][1]));
        Assert.Equal((0.5 + (2.5 / 4)) / 3, week.Rings["time"]!.Value, 6);
        Assert.Equal(1, week.Rings["people"]);
        Assert.Equal(1, week.Rings["body"]);
        Assert.Null(week.Rings["money"]);
        // Rest: no rest minutes yet, five mornings, two evenings.
        Assert.Equal((0 + 1.0 + 0.4) / 3, week.Rings["rest"]!.Value, 6);
        Assert.False(week.AllClosed);
        Assert.Equal(["none", "full", "counts", "some", "missed"], new double?[] { null, 1.2, 0.5, 0.1, 0 }.Select(RingRules.Cell));
        Assert.Equal("70 %", RingRules.Percent(0.7));
        Assert.Equal("–", RingRules.Percent(null));
        Assert.StartsWith("0 ", RingRules.Dash(null), StringComparison.Ordinal);
        Assert.Equal(new Level(2, 200, 200, 0.25).Number, RingRules.Levels([week, week])["people"].Number);
    }

    [Fact]
    public async Task Stage_one_sets_ratings_keeps_them_from_claude_and_takeover_reads_only_the_stored_evaluation()
    {
        var (userId, _) = await app.SignedInAsync();
        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, 'Erika Beispiel', 'person', 'manual')", new { UserId = userId }, transaction));
        var compass = Service<CompassRepository>();
        await compass.SaveRatingsAsync(userId, new Dictionary<string, int> { ["body"] = 8, ["money"] = 2 });
        var seen = "";
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            return new JsonObject
            {
                ["summary"] = "Ruhe fehlt, Menschen tragen.",
                ["suggestions"] = new JsonArray(
                    new JsonObject { ["kind"] = "focus", ["area"] = "rest", ["text"] = "Ruhe: jeden Abend zehn Minuten ohne Bildschirm." },
                    new JsonObject { ["kind"] = "values", ["text"] = "Gehört nicht in Etappe 1" }),
            };
        };
        try
        {
            Assert.Null(await Bearings.SubmitAsync(userId, 1, Form([.. StageOne().Take(4)])));
            Assert.Empty(await Bearings.DoneAsync(userId));
            Assert.Equal("", seen);

            var assessment = (await Bearings.SubmitAsync(userId, 1, Form(("time", "4"), ("people", "8"), ("rest", "2"), ("body", "6"), ("money", "10"), ("people_text", "Mit Erika Beispiel fehlt mir Zeit."))))!;
            Assert.Contains("Menschen (Mit wem fehlt dir gerade echte Zeit?): Mit [Person 1] fehlt mir Zeit.", seen, StringComparison.Ordinal);
            Assert.DoesNotContain("Erika", seen, StringComparison.Ordinal);
            Assert.DoesNotContain("Sehr schwach", seen, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\b(10|8|6|2)\b|von 10|20\d\d", seen.Replace("400 Zeichen", "", StringComparison.Ordinal).Replace("2 bis 3", "", StringComparison.Ordinal));
            Assert.Equal("Ruhe fehlt, Menschen tragen.", assessment.Evaluation.Summary);
            Assert.Equal(["focus"], assessment.Evaluation.Suggestions.Select(s => s.Kind));
            Assert.True(assessment.Evaluated);

            // The new ratings stand, the old ones moved into the history.
            Assert.Equal(new Dictionary<string, int> { ["time"] = 4, ["people"] = 8, ["rest"] = 2, ["body"] = 6, ["money"] = 10 }, (await compass.StateAsync(userId)).Ratings);
            var history = await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(string Area, short Value)>("select area, value from area_rating_history order by area", transaction: transaction));
            Assert.Equal([("body", (short)8), ("money", (short)2)], history);
            Assert.DoesNotContain("Persönlicher Fokus", await compass.ContextLinesAsync(userId));

            Assert.Equal("Diesen Vorschlag gibt es nicht mehr.", await Bearings.TakeOverAsync(userId, 1, 1));
            Assert.Equal("Diesen Vorschlag gibt es nicht mehr.", await Bearings.TakeOverAsync(userId, 1, -1));
            Assert.Equal("Diesen Vorschlag gibt es nicht mehr.", await Bearings.TakeOverAsync(strangerId, 1, 0));
            Assert.Null(await Bearings.TakeOverAsync(userId, 1, 0));
            Assert.Equal(new Bearing("rest", "Ruhe: jeden Abend zehn Minuten ohne Bildschirm.", "", "", ""), await Bearings.BearingAsync(userId));
            Assert.Contains("Persönlicher Fokus: Ruhe. Ruhe: jeden Abend zehn Minuten ohne Bildschirm.", await compass.ContextLinesAsync(userId));
            Assert.Equal(new Bearing(null, "", "", "", ""), await Bearings.BearingAsync(strangerId));
            Assert.Null(await Bearings.LatestAsync(strangerId, 1));
            Assert.Empty((await compass.StateAsync(strangerId)).Ratings);

            // Claude down: the answers stay, the evaluation can be asked for again.
            app.Claude.Answer = _ => throw new HttpRequestException("internal 529");
            var down = (await Bearings.SubmitAsync(userId, 2, Form(("year_text", "Wir wohnen am Wasser."))))!;
            Assert.False(down.Evaluated);
            Assert.Equal(BearingRepository.Unavailable, down.Evaluation.Summary);
            Assert.Equal(new HashSet<int> { 1, 2 }, await Bearings.DoneAsync(userId));
            app.Claude.Answer = prompt =>
            {
                seen = prompt;
                return new JsonObject
                {
                    ["summary"] = "Er will ankommen.",
                    ["suggestions"] = new JsonArray(
                        new JsonObject { ["kind"] = "year", ["text"] = "Wir wohnen am Wasser und arbeiten vier Tage." },
                        new JsonObject { ["kind"] = "season", ["area"] = "body", ["text"] = "Zwölf Läufe" },
                        new JsonObject { ["kind"] = "aside", ["text"] = "Den Podcast bis zum Frühjahr" },
                        new JsonObject { ["kind"] = "values", ["text"] = "Familie, Mut, Ruhe" }),
                };
            };
            var again = (await Bearings.EvaluateAgainAsync(userId, 2))!;
            Assert.True(again.Evaluated);
            Assert.Equal(down.Id, again.Id);
            Assert.Contains("Persönlicher Fokus: Ruhe.", seen, StringComparison.Ordinal);
            Assert.Null(await Bearings.EvaluateAgainAsync(strangerId, 2));

            Assert.Null(await Bearings.TakeOverAsync(userId, 2, 0));
            Assert.Equal("Wir wohnen am Wasser und arbeiten vier Tage.", (await compass.LifelineAsync(userId)).Single(e => e.Level.Code == "year").Goal);
            Assert.Equal("Leg zuerst eine Saison an. Dann kannst du das Ziel übernehmen.", await Bearings.TakeOverAsync(userId, 2, 1));
            var seasons = Service<SeasonRepository>();
            await seasons.StartAsync(userId, SeasonRules.Monday(Service<BerlinClock>().Today), "");
            Assert.Null(await Bearings.TakeOverAsync(userId, 2, 1));
            Assert.Equal(["Zwölf Läufe"], (await seasons.CurrentAsync(userId))!.Goals.Select(g => g.Title));
            Assert.Equal(SeasonRules.AreaTakenMessage, await Bearings.TakeOverAsync(userId, 2, 1));
            Assert.Null(await Bearings.TakeOverAsync(userId, 2, 2));
            Assert.Null(await Bearings.TakeOverAsync(userId, 2, 3));
            Assert.Equal(new Bearing("rest", "Ruhe: jeden Abend zehn Minuten ohne Bildschirm.", "Familie, Mut, Ruhe", "Den Podcast bis zum Frühjahr", ""), await Bearings.BearingAsync(userId));

            app.Claude.Answer = _ => new JsonObject
            {
                ["summary"] = "Es staut sich vor dem Gespräch.",
                ["suggestions"] = new JsonArray(
                    new JsonObject { ["kind"] = "bottleneck", ["text"] = "Zu wenig Erstgespräche", ["derivation"] = "Die Kette staut sich vor dem Gespräch." },
                    new JsonObject { ["kind"] = "week", ["text"] = "Fünf Behörden anrufen" }),
            };
            await Bearings.SubmitAsync(userId, 3, Form(("path_text", "Es dauert lange bis zum Gespräch."), ("eaters", "Mails"), ("eaters", "Erfunden")));
            Assert.Null(await Bearings.TakeOverAsync(userId, 3, 0));
            Assert.Null(await Bearings.TakeOverAsync(userId, 3, 1));
            var state = await compass.StateAsync(userId);
            Assert.Equal(("work", "Zu wenig Erstgespräche"), (state.BottleneckArea, state.BottleneckText));
            Assert.Equal("Die Kette staut sich vor dem Gespräch.", (await Bearings.BearingAsync(userId)).Derivation);
            Assert.Equal("Fünf Behörden anrufen", (await compass.LifelineAsync(userId)).Single(e => e.Level.Code == "week").Goal);
            Assert.Equal(["Mails"], (await Bearings.LatestAsync(userId, 3))!.Answers["eaters"]!["choice"]!.AsArray().Select(n => n!.GetValue<string>()));
        }
        finally
        {
            app.Claude.Answer = _ => [];
        }
    }

    [Fact]
    public async Task The_rings_count_only_the_persons_own_weeks()
    {
        var (userId, _) = await app.SignedInAsync();
        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        var clock = Service<BerlinClock>();
        var monday = CheckinRules.DayFor("week", clock.Today);
        var weekStart = clock.WeekStart.ToUniversalTime();
        var database = Service<Database>();
        async Task DoneAsync(Guid owner, DateTimeOffset at, string? kind = null)
            => await database.AsUserAsync(owner, (connection, transaction) => connection.ExecuteAsync(
                "insert into items (user_id, text, status, done_at, wealth_kind) values (@UserId, 'Erledigt', 'done', @At, @Kind)", new { UserId = owner, At = at, Kind = kind }, transaction));
        for (var i = 0; i < 4; i++)
        {
            await DoneAsync(userId, weekStart.AddHours(1 + i), i < 3 ? "social" : null);
        }

        await DoneAsync(userId, weekStart.AddDays(-7).AddHours(1));
        await DoneAsync(userId, weekStart.AddDays(-70));
        for (var i = 0; i < 9; i++)
        {
            await DoneAsync(strangerId, weekStart.AddHours(2), "social");
        }

        var checkins = Service<CheckinRepository>();
        await checkins.SaveAsync(userId, "morning", new Dictionary<string, IReadOnlyList<string>> { ["recovery"] = ["3"] });
        await checkins.SaveAsync(userId, "week", new Dictionary<string, IReadOnlyList<string>>
        {
            ["time"] = ["1"], ["people"] = ["4"], ["rest"] = ["2"], ["body"] = ["3"], ["money"] = ["0"],
            ["who1"] = ["3"], ["who2"] = ["3"], ["who3"] = ["3"], ["who4"] = ["3"], ["who5"] = ["3"],
        });

        var weeks = await Service<RingRepository>().WeeksAsync(userId);
        Assert.Equal(RingRules.Weeks, weeks.Count);
        Assert.Equal(monday, weeks[^1].Monday);
        Assert.Equal(monday.AddDays(-49), weeks[0].Monday);
        var now = weeks[^1];
        Assert.Equal(4, now.Parts["time"][0].Actual);
        Assert.Equal(1, now.Rings["people"]);
        Assert.Equal(1, now.Parts["rest"].Single(p => p.Name == "Morgen-Check-ins").Actual);
        Assert.Equal(1, weeks[^2].Parts["time"][0].Actual);
        Assert.All(weeks.Take(6), w => Assert.Equal(0, w.Parts["time"][0].Actual));
        Assert.Equal(4, now.Feeling["people"]);
        Assert.Null(weeks[^2].Feeling["people"]);

        var stranger = (await Service<RingRepository>().WeeksAsync(strangerId))[^1];
        Assert.Equal(9, stranger.Parts["time"][0].Actual);
        Assert.Equal(0, stranger.Parts["rest"][0].Actual);
    }

    [Fact]
    public async Task The_pages_work_as_plain_forms()
    {
        var (userId, client) = await app.SignedInAsync();
        app.Claude.Answer = _ => new JsonObject
        {
            ["summary"] = "Ruhe fehlt.",
            ["suggestions"] = new JsonArray(new JsonObject { ["kind"] = "focus", ["area"] = "rest", ["text"] = "Jeden Abend zehn Minuten ohne Bildschirm." }),
        };
        try
        {
            var page = await client.GetAsync("/bearings");
            var html = await page.Content.ReadAsStringAsync();
            Assert.Contains("Etappe 1 · Als Nächstes", html, StringComparison.Ordinal);
            Assert.Contains("href=\"/bearings\"", await client.GetStringAsync("/leben"), StringComparison.Ordinal);
            Assert.Contains("href=\"/rings\"", await client.GetStringAsync("/leben"), StringComparison.Ordinal);

            page = await client.GetAsync("/bearings/1");
            client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
            html = await page.Content.ReadAsStringAsync();
            var token = TokenPattern().Match(html).Groups[1].Value;
            Task<HttpResponseMessage> PostAsync(string url, params (string Key, string Value)[] fields)
                => client.PostAsync(url, new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token)).Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));
            Assert.Contains("Die Stufen bleiben in Life.", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/bearings/4")).StatusCode);

            var refused = await (await PostAsync("/bearings/1", ("time", "4"), ("rest_text", "Kein Raum zum Denken"))).Content.ReadAsStringAsync();
            Assert.Contains("Tipp bei jedem Lebensbereich eine Stufe an.", refused, StringComparison.Ordinal);
            Assert.Contains(">Kein Raum zum Denken</textarea>", refused, StringComparison.Ordinal);
            Assert.Matches("name=\"time\" value=\"4\" checked", refused);

            var saved = await PostAsync("/bearings/1", [.. StageOne(4), ("rest_text", "Kein Raum zum Denken")]);
            Assert.Equal("/bearings/1", saved.Headers.Location!.OriginalString);
            html = await client.GetStringAsync("/bearings/1");
            Assert.Contains("Ruhe fehlt.", html, StringComparison.Ordinal);
            Assert.Contains("Persönlicher Fokus · Ruhe", html, StringComparison.Ordinal);
            Assert.Contains("Weiter zu Etappe 2", html, StringComparison.Ordinal);
            html = await client.GetStringAsync("/bearings/1?again=true");
            Assert.Contains(">Kein Raum zum Denken</textarea>", html, StringComparison.Ordinal);
            Assert.Matches("name=\"rest\" value=\"4\" checked", html);

            var taken = await (await PostAsync("/bearings/1?handler=Take", ("index", "0"))).Content.ReadAsStringAsync();
            Assert.Contains("Übernommen.", taken, StringComparison.Ordinal);
            Assert.Contains("Diesen Vorschlag gibt es nicht mehr.", await (await PostAsync("/bearings/1?handler=Take", ("index", "7"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Contains("Jeden Abend zehn Minuten ohne Bildschirm.", await client.GetStringAsync("/bearings"), StringComparison.Ordinal);

            html = await client.GetStringAsync("/rings");
            Assert.Contains("Level 1", html, StringComparison.Ordinal);
            Assert.Equal(5, Regex.Count(html, "<svg class=\"ring\""));
            Assert.Equal(40, Regex.Count(html, "<li class=\"(none|full|counts|some|missed)\">"));
            Assert.Contains("Kommt, sobald Life dazu etwas misst.", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
            Assert.DoesNotContain("style=", html, StringComparison.Ordinal);

            var (_, stranger) = await app.SignedInAsync("Fremde Person");
            Assert.DoesNotContain("Ruhe fehlt.", await stranger.GetStringAsync("/bearings/1"), StringComparison.Ordinal);
            _ = userId;
        }
        finally
        {
            app.Claude.Answer = _ => [];
        }
    }
}
