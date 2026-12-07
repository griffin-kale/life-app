using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Compass;
using Life.Web.Data;
using Life.Web.Seasons;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Life.Tests;

[Collection("app")]
public sealed partial class SeasonTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private SeasonRepository Seasons => Service<SeasonRepository>();

    private ChallengeRepository Challenges => Service<ChallengeRepository>();

    private DateOnly Today => Service<BerlinClock>().Today;

    [Fact]
    public void Rules_for_the_season()
    {
        var wednesday = new DateOnly(2026, 12, 9);
        var monday = new DateOnly(2026, 12, 7);
        Assert.Equal(monday, SeasonRules.Monday(wednesday));
        Assert.Equal(monday, SeasonRules.Monday(monday));
        Assert.Equal(new DateOnly(2026, 11, 30), SeasonRules.Monday(new DateOnly(2026, 12, 6)));
        Assert.Equal([monday, monday.AddDays(7), monday.AddDays(14), monday.AddDays(21)], SeasonRules.StartChoices(wednesday));
        Assert.Null(SeasonRules.StartError(monday.AddDays(21), wednesday));
        Assert.NotNull(SeasonRules.StartError(monday.AddDays(-7), wednesday));
        Assert.NotNull(SeasonRules.StartError(wednesday, wednesday));
        Assert.NotNull(SeasonRules.StartError(monday.AddDays(28), wednesday));

        Assert.Equal(new DateOnly(2027, 2, 28), SeasonRules.End(monday));
        Assert.Equal(DayOfWeek.Sunday, SeasonRules.End(monday).DayOfWeek);
        Assert.Equal(0, SeasonRules.Week(monday, monday.AddDays(-1)));
        Assert.Equal(1, SeasonRules.Week(monday, monday.AddDays(6)));
        Assert.Equal(2, SeasonRules.Week(monday, monday.AddDays(7)));
        Assert.Equal(12, SeasonRules.Week(monday, SeasonRules.End(monday)));
        Assert.Equal(13, SeasonRules.Week(monday, SeasonRules.End(monday).AddDays(40)));
        Assert.Equal("Winter", SeasonRules.Name(monday));
        Assert.Equal("Frühling", SeasonRules.Name(new DateOnly(2027, 3, 1)));
        Assert.Equal("Sommer", SeasonRules.Name(new DateOnly(2027, 6, 7)));
        Assert.Equal("Herbst", SeasonRules.Name(new DateOnly(2027, 8, 30)));

        Assert.Equal(12, SeasonRules.Target(" 12 "));
        Assert.Null(SeasonRules.Target("0"));
        Assert.Null(SeasonRules.Target("-3"));
        Assert.Null(SeasonRules.Target("1e3"));
        Assert.Null(SeasonRules.Target("viele"));
        Assert.Null(SeasonRules.Target(null));

        Assert.Null(SeasonRules.Pace(3, null, 4));
        Assert.Null(SeasonRules.Pace(3, 12, 0));
        Assert.Equal("im Plan", SeasonRules.Pace(4, 12, 4));
        Assert.Equal("voraus", SeasonRules.Pace(6, 12, 4));
        Assert.Equal("dahinter", SeasonRules.Pace(1, 12, 6));
        Assert.Equal("voraus", SeasonRules.Pace(40, 12, 1));

        Assert.Equal("Wenn der Tag zu voll wird, dann gehe ich zehn Minuten.", SeasonRules.IfThen("Der Tag zu voll wird", "Dann gehe ich zehn Minuten."));
        Assert.Equal("", SeasonRules.IfThen("Keine Lust", ""));

        var goal = new SeasonGoal(Guid.NewGuid(), "body", "Zwölf Läufe", 12, 4, "Keine Lust", "ich laufe nur zehn Minuten", [new Routine(Guid.NewGuid(), "Dienstag früh laufen", "calendar", null)]);
        Assert.Equal("Körper · 4 von 12 · im Plan · 1 Routine", SeasonRules.GoalLine(goal, 4));
        var season = new Season(Guid.NewGuid(), monday, SeasonRules.End(monday), "Weniger, das aber ganz", [goal]);
        Assert.Empty(SeasonRules.ContextLines(season, monday.AddDays(-1)));
        Assert.Empty(SeasonRules.ContextLines(season, SeasonRules.End(monday).AddDays(1)));
        Assert.Equal(
            ["Saison Winter, Woche 1 von 12. Leitsatz: Weniger, das aber ganz", "- Körper: Zwölf Läufe (4 von 12). Routinen: Dienstag früh laufen. Wenn keine Lust, dann ich laufe nur zehn Minuten."],
            SeasonRules.ContextLines(season, wednesday));
    }

    [Fact]
    public void Rules_for_the_challenge()
    {
        Assert.Equal([3, 7, 10], ChallengeRules.Lengths.Select(ChallengeRules.JokersFor));
        Assert.Equal(new DayRating(0, false, false), ChallengeRules.Rate([]));
        Assert.Equal(new DayRating(80, true, false), ChallengeRules.Rate([1, 1]));
        Assert.Equal(new DayRating(93, true, false), ChallengeRules.Rate([2, 2, 1]));
        Assert.Equal(new DayRating(100, true, true), ChallengeRules.Rate([2, 2]));
        Assert.Equal(new DayRating(50, false, false), ChallengeRules.Rate([2, 0]));

        Assert.Equal(["Schreiben", "Laufen"], ChallengeRules.CheckStandards([" Schreiben ", "", null, "Laufen"]));
        Assert.Throws<SeasonRuleException>(() => ChallengeRules.CheckStandards(["", null]));
        Assert.Throws<SeasonRuleException>(() => ChallengeRules.CheckStandards(["a", "Laufen"]));
        Assert.Throws<SeasonRuleException>(() => ChallengeRules.CheckStandards(["Laufen", "laufen"]));
        Assert.Throws<SeasonRuleException>(() => ChallengeRules.CheckStandards(["Eins", "Zwei", "Drei", "Vier"]));

        var start = new DateOnly(2026, 12, 7);
        DateOnly[] jokers = [start.AddDays(2), start.AddDays(40)];
        Assert.Equal(start.AddDays(29), ChallengeRules.End(start, [], 30));
        Assert.Equal(start.AddDays(30), ChallengeRules.End(start, [start.AddDays(2)], 30));
        // A joker after the end moves nothing.
        Assert.Equal(start.AddDays(30), ChallengeRules.End(start, jokers, 30));
        Assert.Equal(0, ChallengeRules.DayNumber(start, start.AddDays(-1), jokers, 30));
        Assert.Equal(1, ChallengeRules.DayNumber(start, start, jokers, 30));
        Assert.Equal(0, ChallengeRules.DayNumber(start, start.AddDays(2), jokers, 30));
        Assert.Equal(3, ChallengeRules.DayNumber(start, start.AddDays(3), jokers, 30));
        Assert.Equal(30, ChallengeRules.DayNumber(start, start.AddDays(30), jokers, 30));
        Assert.Equal(0, ChallengeRules.DayNumber(start, start.AddDays(31), jokers, 30));

        var first = new Standard(Guid.NewGuid(), "Schreiben", "check");
        var second = new Standard(Guid.NewGuid(), "Laufen", "check");
        var today = start.AddDays(3);
        var challenge = new Challenge(Guid.NewGuid(), "Dreißig Tage", start, 30, 3, [first, second], [start.AddDays(2)], new Dictionary<(Guid, DateOnly), int>
        {
            [(first.Id, start)] = 2, [(second.Id, start)] = 2,
            [(first.Id, start.AddDays(1))] = 1, [(second.Id, start.AddDays(1))] = 2,
            [(first.Id, today)] = 1,
        })
        {
            Life = new Dictionary<DateOnly, IReadOnlyList<LifeTask>>
            {
                [start] = [.. LifeTaskRules.Areas.Select(a => new LifeTask(a.Code, "Erfundene Aufgabe", true))],
                [start.AddDays(1)] = [.. LifeTaskRules.Areas.Select(a => new LifeTask(a.Code, "Erfundene Aufgabe", true))],
            },
        };
        var grid = ChallengeRules.Grid(challenge, today);
        Assert.Equal(30, grid.Count);
        Assert.Equal(["full", "counts", "today", "open"], grid.Take(4).Select(c => c.State));
        Assert.Equal(today, grid[2].Day);
        Assert.Equal("missed", ChallengeRules.Grid(challenge, today.AddDays(1))[2].State);

        Assert.Equal("Vor dem Start gibt es keinen Joker.", ChallengeRules.JokerError(challenge, start.AddDays(-1), today, 0, true));
        Assert.Equal("Für vergangene Tage gibt es keinen Joker.", ChallengeRules.JokerError(challenge, start, today, 0, true));
        Assert.Null(ChallengeRules.JokerError(challenge, today, today, 599, true));
        Assert.Equal("Für heute geht ein Joker nur bis 10 Uhr.", ChallengeRules.JokerError(challenge, today, today, 600, true));
        Assert.Null(ChallengeRules.JokerError(challenge, today.AddDays(1), today, 1200, true));
        Assert.Equal("Dieser Tag liegt nach dem Ende der Challenge.", ChallengeRules.JokerError(challenge, start.AddDays(31), today, 0, true));
        Assert.Equal("Dieser Tag ist kein Joker.", ChallengeRules.JokerError(challenge, today.AddDays(1), today, 0, false));
        var full = challenge with { JokerDays = [start.AddDays(2), today.AddDays(1), today.AddDays(2)] };
        Assert.Equal("Dieser Tag ist schon ein Joker.", ChallengeRules.JokerError(full, today.AddDays(1), today, 0, true));
        Assert.Equal("Alle Joker sind vergeben.", ChallengeRules.JokerError(full, today.AddDays(5), today, 0, true));
        Assert.Null(ChallengeRules.JokerError(full, today.AddDays(1), today, 0, false));

        Assert.Equal(
            ["Challenge „Dreißig Tage“: Tag 3 von 30. Tägliche Standards: Schreiben; Laufen, dazu fünf kleine Leben-Aufgaben. Die Hälfte jedes Standards plus alle Leben-Aufgaben, und der Tag zählt.", "Heute 40 %, es fehlt noch: Laufen, 5 Leben-Aufgaben."],
            ChallengeRules.ContextLines(challenge, today));
        Assert.Empty(ChallengeRules.ContextLines(challenge, start.AddDays(2)));
        Assert.Empty(ChallengeRules.ContextLines(challenge, start.AddDays(-1)));
    }

    [Fact]
    public async Task A_season_holds_three_goals_one_per_area_and_three_routines_each_and_the_database_holds_the_limits_too()
    {
        var (userId, _) = await app.SignedInAsync();
        var monday = SeasonRules.Monday(Today);
        Assert.Null(await Seasons.CurrentAsync(userId));
        await Assert.ThrowsAsync<SeasonRuleException>(() => Seasons.StartAsync(userId, monday.AddDays(1), ""));
        await Assert.ThrowsAsync<SeasonRuleException>(() => Seasons.StartAsync(userId, monday.AddDays(-7), ""));

        var seasonId = await Seasons.StartAsync(userId, monday, "  Weniger,\n das aber ganz ");
        var overlap = await Assert.ThrowsAsync<SeasonRuleException>(() => Seasons.StartAsync(userId, monday.AddDays(7), ""));
        Assert.Equal(SeasonRules.OverlapMessage, overlap.Message);

        var body = (await Seasons.AddGoalAsync(userId, seasonId, "body", "Zwölf Läufe", 12))!.Value;
        Assert.Equal(SeasonRules.AreaTakenMessage, (await Assert.ThrowsAsync<SeasonRuleException>(() => Seasons.AddGoalAsync(userId, seasonId, "body", "Noch ein Körperziel", null))).Message);
        await Assert.ThrowsAsync<SeasonRuleException>(() => Seasons.AddGoalAsync(userId, seasonId, "garden", "Unbekannter Bereich", null));
        await Assert.ThrowsAsync<SeasonRuleException>(() => Seasons.AddGoalAsync(userId, seasonId, "money", "x", null));
        await Seasons.AddGoalAsync(userId, seasonId, "money", "Rücklage für drei Monate", null);
        await Seasons.AddGoalAsync(userId, seasonId, "people", "Jede Woche ein Abend zu zweit", null);
        Assert.Equal(SeasonRules.GoalLimitMessage, (await Assert.ThrowsAsync<SeasonRuleException>(() => Seasons.AddGoalAsync(userId, seasonId, "time", "Ein viertes Ziel", null))).Message);

        // The limit also holds when a code path writes past the repository.
        var direct = await Assert.ThrowsAsync<PostgresException>(() => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into season_goals (season_id, user_id, area, title) values (@SeasonId, @UserId, 'rest', 'Am Regelwerk vorbei')", new { SeasonId = seasonId, UserId = userId }, transaction)));
        Assert.Equal("LF002", direct.SqlState);

        foreach (var title in new[] { "Dienstag früh laufen", "Donnerstag früh laufen", "Sonntag lang laufen" })
        {
            Assert.True(await Seasons.AddRoutineAsync(userId, body, title, title.StartsWith('S') ? "ritual" : "kalender"));
        }

        Assert.Equal(SeasonRules.RoutineLimitMessage, (await Assert.ThrowsAsync<SeasonRuleException>(() => Seasons.AddRoutineAsync(userId, body, "Eine vierte Routine", "ritual"))).Message);

        Assert.True(await Seasons.ChangeGoalAsync(userId, body, "Zwölf Läufe am Stück", 12, 3, "Keine Lust", "ich laufe nur zehn Minuten"));
        Assert.True(await Seasons.StepAsync(userId, body, true));
        var season = (await Seasons.CurrentAsync(userId))!;
        Assert.Equal("Weniger, das aber ganz", season.Motto);
        Assert.Equal(["body", "money", "people"], season.Goals.Select(g => g.Area));
        var goal = season.Goals[0];
        Assert.Equal(("Zwölf Läufe am Stück", 12, 4), (goal.Title, goal.Target, goal.Progress));
        Assert.Equal(["calendar", "calendar", "ritual"], goal.Routines.Select(r => r.Kind));
        for (var i = 0; i < 6; i++)
        {
            await Seasons.StepAsync(userId, goal.Id, false);
        }

        Assert.Equal(0, (await Seasons.CurrentAsync(userId))!.Goals[0].Progress);

        // One rating per routine and week: a second one replaces the first, an unknown one clears it.
        var routine = goal.Routines[0];
        Assert.True(await Seasons.RateAsync(userId, routine.Id, "off"));
        Assert.True(await Seasons.RateAsync(userId, routine.Id, "on_course"));
        Assert.Equal("on_course", (await Seasons.CurrentAsync(userId))!.Goals[0].Routines[0].Rating);
        Assert.True(await Seasons.RateAsync(userId, routine.Id, "großartig"));
        Assert.Null((await Seasons.CurrentAsync(userId))!.Goals[0].Routines[0].Rating);
        await Seasons.RateAsync(userId, routine.Id, "adjust");

        // Another person sees and changes nothing of it, and cannot hang a goal on a foreign season.
        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        Assert.Null(await Seasons.CurrentAsync(strangerId));
        Assert.Null(await Seasons.AddGoalAsync(strangerId, seasonId, "time", "Gekapertes Ziel", null));
        Assert.False(await Seasons.ChangeGoalAsync(strangerId, goal.Id, "Gekapert", null, 0, "", ""));
        Assert.False(await Seasons.StepAsync(strangerId, goal.Id, true));
        Assert.False(await Seasons.AddRoutineAsync(strangerId, goal.Id, "Gekaperte Routine", "ritual"));
        Assert.False(await Seasons.RateAsync(strangerId, routine.Id, "off"));
        Assert.Equal(0, await Seasons.RemoveRoutineAsync(strangerId, routine.Id));
        Assert.Equal(0, await Seasons.RemoveGoalAsync(strangerId, goal.Id));
        Assert.Equal(0, await Seasons.DiscardAsync(strangerId, seasonId));
        var foreign = await Assert.ThrowsAsync<PostgresException>(() => Service<Database>().AsUserAsync(strangerId, (connection, transaction) => connection.ExecuteAsync(
            "insert into season_goals (season_id, user_id, area, title) values (@SeasonId, @UserId, 'time', 'Fremdes Ziel')", new { SeasonId = seasonId, UserId = strangerId }, transaction)));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, foreign.SqlState);
        Assert.Equal("adjust", (await Seasons.CurrentAsync(userId))!.Goals[0].Routines[0].Rating);

        // A season that has not started yet takes no rating.
        var plannedId = await Seasons.StartAsync(strangerId, monday.AddDays(7), "");
        var plannedGoal = (await Seasons.AddGoalAsync(strangerId, plannedId, "rest", "Abends ohne Handy", null))!.Value;
        await Seasons.AddRoutineAsync(strangerId, plannedGoal, "Handy ab neun in die Küche", "ritual");
        Assert.False(await Seasons.RateAsync(strangerId, (await Seasons.CurrentAsync(strangerId))!.Goals[0].Routines[0].Id, "on_course"));

        Assert.Equal(1, await Seasons.RemoveGoalAsync(userId, goal.Id));
        Assert.Equal(2, (await Seasons.CurrentAsync(userId))!.Goals.Count);
        Assert.Equal(1, await Seasons.DiscardAsync(userId, seasonId));
        Assert.Null(await Seasons.CurrentAsync(userId));
    }

    [Fact]
    public async Task A_challenge_is_one_at_a_time_marks_count_only_today_and_jokers_follow_the_rules()
    {
        var (userId, _) = await app.SignedInAsync();
        var today = Today;
        await Assert.ThrowsAsync<SeasonRuleException>(() => Challenges.StartAsync(userId, "x", 30, today, ["Schreiben"]));
        await Assert.ThrowsAsync<SeasonRuleException>(() => Challenges.StartAsync(userId, "Dreißig Tage", 31, today, ["Schreiben"]));
        await Assert.ThrowsAsync<SeasonRuleException>(() => Challenges.StartAsync(userId, "Dreißig Tage", 30, today.AddDays(2), ["Schreiben"]));
        await Assert.ThrowsAsync<SeasonRuleException>(() => Challenges.StartAsync(userId, "Dreißig Tage", 30, today.AddDays(-1), ["Schreiben"]));
        await Assert.ThrowsAsync<SeasonRuleException>(() => Challenges.StartAsync(userId, "Dreißig Tage", 30, today, []));
        Assert.Null(await Challenges.OpenAsync(userId));

        await Challenges.StartAsync(userId, "Dreißig Tage", 30, today, ["Schreiben", "Laufen", ""]);
        Assert.Equal(ChallengeRules.OpenMessage, (await Assert.ThrowsAsync<SeasonRuleException>(() => Challenges.StartAsync(userId, "Noch eine", 30, today, ["Lesen"]))).Message);
        var challenge = (await Challenges.OpenAsync(userId))!;
        Assert.Equal((30, 3), (challenge.Days, challenge.Jokers));
        Assert.Equal(["Schreiben", "Laufen"], challenge.Standards.Select(s => s.Name));

        // A fourth standard past the repository is stopped by the database.
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into challenge_standards (challenge_id, user_id, name, position) values (@Id, @UserId, 'Lesen', 2)", new { challenge.Id, UserId = userId }, transaction));
        var direct = await Assert.ThrowsAsync<PostgresException>(() => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into challenge_standards (challenge_id, user_id, name, position) values (@Id, @UserId, 'Vierter', 3)", new { challenge.Id, UserId = userId }, transaction)));
        Assert.Equal("LF002", direct.SqlState);
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "delete from challenge_standards where challenge_id = @Id and name = 'Lesen'", new { challenge.Id }, transaction));

        var (write, run) = (challenge.Standards[0].Id, challenge.Standards[1].Id);
        Assert.True(await Challenges.MarkAsync(userId, write, 2));
        Assert.True(await Challenges.MarkAsync(userId, run, 1));
        Assert.True(await Challenges.MarkAsync(userId, run, 2));
        Assert.True(await Challenges.MarkAsync(userId, write, 1));
        Assert.False(await Challenges.MarkAsync(userId, write, 3));
        Assert.False(await Challenges.MarkAsync(userId, Guid.NewGuid(), 1));
        challenge = (await Challenges.OpenAsync(userId))!;
        Assert.Equal(new DayRating(90, true, false), ChallengeRules.Rate(ChallengeRules.MarksOn(challenge, today)));
        Assert.True(await Challenges.MarkAsync(userId, write, 0));
        Assert.False(ChallengeRules.Rate(ChallengeRules.MarksOn((await Challenges.OpenAsync(userId))!, today)).Counts);

        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        Assert.Null(await Challenges.OpenAsync(strangerId));
        Assert.False(await Challenges.MarkAsync(strangerId, run, 2));
        Assert.False(await Challenges.JokerAsync(strangerId, today.AddDays(1), true));
        Assert.Equal(0, await Challenges.EndAsync(strangerId));
        await Challenges.StartAsync(strangerId, "Die der anderen", 66, today.AddDays(1), ["Lesen"]);
        // Before the first day nothing can be marked.
        Assert.False(await Challenges.MarkAsync(strangerId, (await Challenges.OpenAsync(strangerId))!.Standards[0].Id, 2));
        Assert.False(await Challenges.MarkAsync(strangerId, run, 2));

        // Jokers: tomorrow always, today only before ten, three in total, each moves the end by a day.
        var start = app.Clock.Now;
        try
        {
            var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
            var noon = today.ToDateTime(new TimeOnly(12, 0));
            app.Clock.Now = new DateTimeOffset(noon, berlin.GetUtcOffset(noon));
            Assert.Equal("Für heute geht ein Joker nur bis 10 Uhr.", (await Assert.ThrowsAsync<SeasonRuleException>(() => Challenges.JokerAsync(userId, today, true))).Message);
            var nine = today.ToDateTime(new TimeOnly(9, 59));
            app.Clock.Now = new DateTimeOffset(nine, berlin.GetUtcOffset(nine));
            Assert.True(await Challenges.JokerAsync(userId, today, true));
            Assert.False(await Challenges.MarkAsync(userId, run, 1));
            Assert.Empty(await Challenges.ContextLinesAsync(userId));
            Assert.True(await Challenges.JokerAsync(userId, today, false));
            Assert.True(await Challenges.JokerAsync(userId, today.AddDays(1), true));
            Assert.True(await Challenges.JokerAsync(userId, today.AddDays(2), true));
            Assert.True(await Challenges.JokerAsync(userId, today.AddDays(3), true));
            Assert.Equal("Alle Joker sind vergeben.", (await Assert.ThrowsAsync<SeasonRuleException>(() => Challenges.JokerAsync(userId, today.AddDays(4), true))).Message);
            challenge = (await Challenges.OpenAsync(userId))!;
            Assert.Equal(today.AddDays(32), ChallengeRules.End(challenge.StartsOn, challenge.JokerDays, challenge.Days));
        }
        finally
        {
            app.Clock.Now = start;
        }

        Assert.Equal(1, await Challenges.EndAsync(userId));
        Assert.Null(await Challenges.OpenAsync(userId));
        await Challenges.StartAsync(userId, "Die nächste", 66, today, ["Lesen"]);
        Assert.Equal(7, (await Challenges.OpenAsync(userId))!.Jokers);
    }

    [Fact]
    public async Task What_counts_carries_the_season_and_a_running_challenge_stands_in_for_it()
    {
        var (userId, _) = await app.SignedInAsync();
        var compass = Service<CompassRepository>();
        var today = Today;
        var seasonId = await Seasons.StartAsync(userId, SeasonRules.Monday(today), "Weniger, das aber ganz");
        await Seasons.AddGoalAsync(userId, seasonId, "body", "Zwölf Läufe", 12);

        var lines = await compass.ContextLinesAsync(userId);
        Assert.Contains(lines, l => l.StartsWith("Saison ", StringComparison.Ordinal) && l.Contains("Woche 1 von 12. Leitsatz: Weniger, das aber ganz", StringComparison.Ordinal));
        Assert.Contains("- Körper: Zwölf Läufe (0 von 12)", lines);

        await Challenges.StartAsync(userId, "Dreißig Tage", 30, today, ["Schreiben"]);
        lines = await compass.ContextLinesAsync(userId);
        Assert.DoesNotContain(lines, l => l.StartsWith("Saison ", StringComparison.Ordinal));
        Assert.Contains("Heute 0 %, es fehlt noch: Schreiben, 5 Leben-Aufgaben.", lines);
        Assert.Contains(lines, l => l.StartsWith("Challenge „Dreißig Tage“: Tag 1 von 30.", StringComparison.Ordinal));
        // Only the week and the day number go out, never a date.
        Assert.All(lines, l => Assert.DoesNotMatch(@"\b20\d\d\b|\d{1,2}\.\d{1,2}\.", l));

        await Challenges.EndAsync(userId);
        Assert.Contains(await compass.ContextLinesAsync(userId), l => l.StartsWith("Saison ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_pages_lead_from_leben_through_season_goal_and_challenge_and_work_without_script()
    {
        var (userId, client) = await app.SignedInAsync();
        app.Claude.Answer = _ => [];
        var leben = await client.GetStringAsync("/leben");
        Assert.Contains("href=\"/season\"", leben, StringComparison.Ordinal);
        Assert.Contains("href=\"/challenge\"", leben, StringComparison.Ordinal);

        var page = await client.GetAsync("/season");
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var html = await page.Content.ReadAsStringAsync();
        var token = TokenPattern().Match(html).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string url, params (string Key, string Value)[] fields)
            => client.PostAsync(url, new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token)).ToDictionary(f => f.Key, f => f.Value)));

        Assert.Contains("Saison starten", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
        var monday = SeasonRules.Monday(Today).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"<option value=\"{monday}\">", html, StringComparison.Ordinal);

        // Without the token nothing is written.
        var bare = await client.PostAsync("/season?handler=Start", new FormUrlEncodedContent(new Dictionary<string, string> { ["start"] = monday }));
        Assert.Equal(HttpStatusCode.BadRequest, bare.StatusCode);
        Assert.Null(await Seasons.CurrentAsync(userId));

        Assert.Contains("Wähl einen Montag", await (await PostAsync("/season?handler=Start", ("start", "bald"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("/season", (await PostAsync("/season?handler=Start", ("start", monday), ("motto", "Weniger, das aber ganz"))).Headers.Location!.OriginalString);
        var season = (await Seasons.CurrentAsync(userId))!;
        var seasonId = season.Id.ToString();
        await PostAsync("/season?handler=Goal", ("seasonId", seasonId), ("area", "body"), ("title", "Zwölf Läufe <b>"), ("target", "12"));
        var refused = await PostAsync("/season?handler=Goal", ("seasonId", seasonId), ("area", "body"), ("title", "Noch ein Körperziel"), ("target", ""));
        Assert.Contains(SeasonRules.AreaTakenMessage, await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        html = await client.GetStringAsync("/season");
        Assert.Contains("Woche 1 von 12", html, StringComparison.Ordinal);
        Assert.Contains("Zwölf Läufe &lt;b&gt;", html, StringComparison.Ordinal);
        Assert.Contains("Körper · 0 von 12", html, StringComparison.Ordinal);
        // The area that is taken is no longer offered.
        Assert.DoesNotContain("<option value=\"body\">", html, StringComparison.Ordinal);

        var goalUrl = "/goal/" + (await Seasons.CurrentAsync(userId))!.Goals[0].Id;
        await PostAsync(goalUrl + "?handler=Routine", ("title", "Dienstag früh laufen"), ("kind", "calendar"));
        await PostAsync(goalUrl + "?handler=Step", ("up", "true"));
        await PostAsync(goalUrl + "?handler=Save", ("title", "Zwölf Läufe"), ("target", "12"), ("progress", "5"), ("ifText", "Keine Lust"), ("thenText", "ich laufe nur zehn Minuten"));
        var routineId = (await Seasons.CurrentAsync(userId))!.Goals[0].Routines[0].Id.ToString();
        await PostAsync(goalUrl + "?handler=Rate", ("routineId", routineId), ("rating", "on_course"));
        html = await client.GetStringAsync(goalUrl);
        Assert.Contains("Körper · 5 von 12 · voraus · 1 Routine · Wenn keine Lust, dann ich laufe nur zehn Minuten.", html, StringComparison.Ordinal);
        Assert.Contains("<button aria-pressed=\"true\">Auf Kurs</button>", html, StringComparison.Ordinal);
        Assert.Contains("<button aria-pressed=\"false\">Daneben</button>", html, StringComparison.Ordinal);
        Assert.Contains("Schreib das Ziel", await (await PostAsync(goalUrl + "?handler=Save", ("title", "x"), ("target", ""), ("progress", "0"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        html = await client.GetStringAsync("/challenge");
        Assert.Contains("Challenge starten", html, StringComparison.Ordinal);
        Assert.Contains("Zwei Standards heißen gleich.", await (await PostAsync("/challenge?handler=Start", ("name", "Dreißig Tage"), ("days", "30"), ("tomorrow", "false"), ("standard1", "Schreiben"), ("standard2", "schreiben"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await PostAsync("/challenge?handler=Start", ("name", "Dreißig Tage"), ("days", "30"), ("tomorrow", "false"), ("standard1", "Schreiben"), ("standard2", "Laufen"), ("standard3", ""));
        var challenge = (await Challenges.OpenAsync(userId))!;
        await PostAsync("/challenge?handler=Mark", ("standardId", challenge.Standards[0].Id.ToString()), ("value", "2"));
        await PostAsync("/challenge?handler=Mark", ("standardId", challenge.Standards[1].Id.ToString()), ("value", "1"));
        html = await client.GetStringAsync("/challenge");
        // Without the five life tasks the day does not count yet. The first look prescribed them; Claude gave nothing, so the fixed ones stand.
        Assert.Contains("Tag 1 von 30 · heute 90 % · fehlt noch: 5 Leben-Aufgaben", html, StringComparison.Ordinal);
        Assert.Contains("<li class=\"today\"><span class=\"sr\">Tag 1: heute</span></li>", html, StringComparison.Ordinal);
        Assert.Contains("30 Liegestütze in drei Sätzen", html, StringComparison.Ordinal);
        foreach (var (area, _) in LifeTaskRules.Areas)
        {
            await PostAsync("/challenge?handler=Life", ("area", area), ("done", "true"));
        }

        await PostAsync("/challenge?handler=Life", ("area", "garden"), ("done", "true"));
        html = await client.GetStringAsync("/challenge");
        Assert.Contains("Tag 1 von 30 · heute 90 % · der Tag zählt", html, StringComparison.Ordinal);
        Assert.Equal(5, Regex.Count(html, "class=\"check checked\" aria-pressed=\"true\""));
        Assert.Contains("1 Tage zählen, davon 0 voll", html, StringComparison.Ordinal);
        Assert.Contains("Leben 5 von 5: an 1 Tag", html, StringComparison.Ordinal);
        Assert.Equal(30, Regex.Count(html, "<li class=\"(full|counts|missed|today|open)\">"));
        Assert.Contains("<li class=\"counts\"><span class=\"sr\">Tag 1: zählt</span></li>", html, StringComparison.Ordinal);
        Assert.Contains("3 Joker frei", html, StringComparison.Ordinal);
        Assert.Contains("Joker für morgen", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);

        leben = await client.GetStringAsync("/leben");
        Assert.Contains("Woche 1 von 12 · Zwölf Läufe", leben, StringComparison.Ordinal);
        Assert.Contains("Dreißig Tage · Tag 1 von 30", leben, StringComparison.Ordinal);

        var (_, stranger) = await app.SignedInAsync("Fremde Person");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(goalUrl)).StatusCode);
        Assert.DoesNotContain("Zwölf Läufe", await stranger.GetStringAsync("/season"), StringComparison.Ordinal);
        Assert.DoesNotContain("Dreißig Tage", await stranger.GetStringAsync("/challenge"), StringComparison.Ordinal);

        await PostAsync("/challenge?handler=End");
        Assert.Null(await Challenges.OpenAsync(userId));
        await PostAsync(goalUrl + "?handler=Remove");
        await PostAsync("/season?handler=Discard", ("seasonId", seasonId));
        Assert.Null(await Seasons.CurrentAsync(userId));
    }
}
