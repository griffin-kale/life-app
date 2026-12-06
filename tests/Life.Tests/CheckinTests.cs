using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Checkins;
using Life.Web.Compass;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

[Collection("app")]
public sealed partial class CheckinTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private CheckinRepository Checkins => Service<CheckinRepository>();

    private static Dictionary<string, IReadOnlyList<string>> Form(params (string Key, string Value)[] fields)
        => fields.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(f => f.Value)]);

    private static (string Key, string Value)[] WeekFields(string value = "3")
        => [.. CheckinRules.Areas.Select(a => (a.Code, value))];

    private static (string Key, string Value)[] WhoFields(string value)
        => [.. CheckinRules.Who.Select(q => (q.Code, value))];

    private async Task<Guid> ItemAsync(Guid userId, string text, bool onToday, int rank = 0, string status = "sorted", DateTimeOffset? doneAt = null)
    {
        var id = Guid.NewGuid();
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into items (id, user_id, text, status, on_today, today_rank, pile, done_at) values (@Id, @UserId, @Text, @Status, @OnToday, @Rank, @Pile, @DoneAt)",
            new { Id = id, UserId = userId, Text = text, Status = status, OnToday = onToday, Rank = onToday ? rank : (int?)null, Pile = status == "done" ? null : onToday ? "now" : "week", DoneAt = doneAt }, transaction));
        return id;
    }

    [Fact]
    public void Rules_take_only_answers_that_stand_in_the_questionnaire()
    {
        Assert.Null(CheckinRules.Check("morning", Form()));
        Assert.Null(CheckinRules.Check("morning", Form(("recovery", "6"))));
        Assert.Null(CheckinRules.Check("morning", Form(("recovery", "0"))));
        Assert.Null(CheckinRules.Check("morning", Form(("recovery", "drei"))));
        Assert.Null(CheckinRules.Check("noon", Form(("recovery", "3"))));
        Assert.Equal("{\"recovery\":3}", CheckinRules.Check("morning", Form(("recovery", "3"), ("day", "5"), ("fremd", "x")))!.ToJsonString());

        Assert.Null(CheckinRules.Check("evening", Form(("drains", "team"))));
        var evening = CheckinRules.Check("evening", Form(("day", "4"), ("drains", "team"), ("drains", "erfunden"), ("drains", "sleep"), ("good", "  Gelaufen \r\n\r\n Früh im Bett\u0007 ")))!;
        Assert.Equal(4, evening["day"]!.GetValue<int>());
        Assert.Equal(["team", "sleep"], evening["drains"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("Gelaufen\nFrüh im Bett", evening["good"]!.GetValue<string>());
        Assert.False(CheckinRules.Check("evening", Form(("day", "1")))!.ContainsKey("drains"));
        Assert.True(CheckinRules.Check("evening", Form(("day", "1"), ("good", new string('x', 9000))))!["good"]!.GetValue<string>().Length <= CheckinRules.MaxGood);

        Assert.Null(CheckinRules.Check("week", Form([.. WeekFields().Take(4)])));
        Assert.Null(CheckinRules.Check("week", Form([.. WeekFields("5")])));
        var week = CheckinRules.Check("week", Form([.. WeekFields(), ("bottleneck", "smaller"), ("who1", "5")]))!;
        Assert.Equal("smaller", week["bottleneck"]!.GetValue<string>());
        Assert.False(week.ContainsKey("who1"));
        Assert.False(CheckinRules.Check("week", Form([.. WeekFields(), ("bottleneck", "weg")]))!.ContainsKey("bottleneck"));
        // When the WHO-5 is due, all five are required.
        Assert.Null(CheckinRules.Check("week", Form([.. WeekFields(), .. WhoFields("4").Take(4)]), withWho: true));
        Assert.Null(CheckinRules.Check("week", Form([.. WeekFields(), .. WhoFields("6")]), withWho: true));
        var withWho = CheckinRules.Check("week", Form([.. WeekFields(), .. WhoFields("4")]), withWho: true)!;
        Assert.Equal(80, CheckinRules.Who5(withWho));
        Assert.Equal(0, CheckinRules.Who5(CheckinRules.Check("week", Form([.. WeekFields(), .. WhoFields("0")]), withWho: true)));
        Assert.Null(CheckinRules.Who5(week));
        Assert.Null(CheckinRules.Who5(null));

        var monday = new DateOnly(2026, 12, 7);
        Assert.Equal(monday, CheckinRules.DayFor("week", new DateOnly(2026, 12, 13)));
        Assert.Equal(new DateOnly(2026, 12, 13), CheckinRules.DayFor("evening", new DateOnly(2026, 12, 13)));
        Assert.True(CheckinRules.WhoDue(null, monday));
        Assert.False(CheckinRules.WhoDue(monday.AddDays(-7), monday));
        Assert.True(CheckinRules.WhoDue(monday.AddDays(-14), monday));

        Assert.Equal("morning", CheckinRules.DueNow(8 * 60, false, false));
        Assert.Null(CheckinRules.DueNow(8 * 60, true, false));
        Assert.Null(CheckinRules.DueNow(14 * 60, false, false));
        Assert.Equal("evening", CheckinRules.DueNow(17 * 60, false, false));
        Assert.Null(CheckinRules.DueNow(22 * 60, false, true));
    }

    [Fact]
    public async Task One_checkin_per_kind_and_day_the_weekly_one_on_the_monday_and_nobody_else_sees_it()
    {
        var (userId, _) = await app.SignedInAsync();
        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        var clock = Service<BerlinClock>();
        var monday = CheckinRules.DayFor("week", clock.Today);

        Assert.Equal(new CheckinState(false, false, false, false, true, null), await Checkins.StateAsync(userId));
        Assert.False(await Checkins.SaveAsync(userId, "morning", Form()));
        Assert.False(await Checkins.SaveAsync(userId, "noon", Form(("recovery", "3"))));
        Assert.True(await Checkins.SaveAsync(userId, "morning", Form(("recovery", "2"))));
        Assert.True(await Checkins.SaveAsync(userId, "morning", Form(("recovery", "4"))));
        Assert.Equal(4, (await Checkins.FindAsync(userId, "morning", clock.Today))!["recovery"]!.GetValue<int>());
        Assert.Equal(1, await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<int>("select count(*)::int from checkins", transaction: transaction)));
        Assert.True(await Checkins.SaveAsync(userId, "evening", Form(("day", "5"), ("good", "Gelaufen"))));

        // The first weekly check-in needs the WHO-5, the one a week later does not, the one after two weeks does again.
        Assert.False(await Checkins.SaveAsync(userId, "week", Form(WeekFields())));
        Assert.True(await Checkins.SaveAsync(userId, "week", Form([.. WeekFields(), .. WhoFields("3"), ("bottleneck", "same")])));
        Assert.NotNull(await Checkins.FindAsync(userId, "week", monday));
        Assert.Equal(new CheckinState(true, true, true, false, false, 60), await Checkins.StateAsync(userId));
        Assert.Equal(1, await Checkins.StartWeekAsync(userId));
        Assert.Equal(0, await Checkins.StartWeekAsync(userId));
        Assert.True((await Checkins.StateAsync(userId)).WeekStarted);

        Assert.Null(await Checkins.FindAsync(strangerId, "morning", clock.Today));
        Assert.Equal(new CheckinState(false, false, false, false, true, null), await Checkins.StateAsync(strangerId));
        Assert.Equal(0, await Service<Database>().AsUserAsync(strangerId, (connection, transaction) => connection.ExecuteScalarAsync<int>("select count(*)::int from checkins", transaction: transaction)));

        var start = app.Clock.Now;
        try
        {
            app.Clock.Now = start.AddDays(7);
            Assert.Equal(new CheckinState(false, false, false, false, false, 60), await Checkins.StateAsync(userId));
            Assert.True(await Checkins.SaveAsync(userId, "week", Form(WeekFields("1"))));
            app.Clock.Now = start.AddDays(14);
            var state = await Checkins.StateAsync(userId);
            Assert.True(state.WhoDue);
            Assert.Equal(60, state.LastWho);
            Assert.False(await Checkins.SaveAsync(userId, "week", Form(WeekFields())));
            Assert.True(await Checkins.SaveAsync(userId, "week", Form([.. WeekFields(), .. WhoFields("1")])));
            Assert.Equal(20, (await Checkins.StateAsync(userId)).LastWho);
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task The_review_counts_last_week_only_done_tasks_focus_time_and_time_per_active_project()
    {
        var (userId, _) = await app.SignedInAsync();
        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        var clock = Service<BerlinClock>();
        var weekStart = clock.WeekStart.ToUniversalTime();
        var projects = Service<ProjectRepository>();
        var garden = await projects.CreateAsync(userId, "Garten", "time", 2, "");
        var parked = await projects.CreateAsync(userId, "Keller", "time", 2, "", active: false);

        await ItemAsync(userId, "Letzte Woche erledigt", false, status: "done", doneAt: weekStart.AddHours(-1));
        await ItemAsync(userId, "Auch letzte Woche", false, status: "done", doneAt: weekStart.AddDays(-7));
        await ItemAsync(userId, "Vorletzte Woche", false, status: "done", doneAt: weekStart.AddDays(-7).AddMinutes(-1));
        await ItemAsync(userId, "Diese Woche", false, status: "done", doneAt: weekStart);
        await ItemAsync(strangerId, "Fremd erledigt", false, status: "done", doneAt: weekStart.AddDays(-2));
        async Task BlockAsync(Guid owner, Guid? projectId, DateTimeOffset startedAt, int minutes)
            => await Service<Database>().AsUserAsync(owner, (connection, transaction) => connection.ExecuteAsync(
                "insert into focus_blocks (user_id, project_id, title, started_at, ended_at, minutes) values (@UserId, @ProjectId, 'Block', @StartedAt, @EndedAt, @Minutes)",
                new { UserId = owner, ProjectId = projectId, StartedAt = startedAt, EndedAt = startedAt.AddMinutes(minutes), Minutes = minutes }, transaction));
        await BlockAsync(userId, garden, weekStart.AddDays(-3), 50);
        await BlockAsync(userId, garden, weekStart.AddDays(-1), 25);
        await BlockAsync(userId, parked, weekStart.AddDays(-1), 30);
        await BlockAsync(userId, null, weekStart.AddDays(-2), 10);
        await BlockAsync(userId, garden, weekStart.AddDays(-8), 99);
        await BlockAsync(userId, garden, weekStart.AddHours(1), 77);
        await BlockAsync(strangerId, null, weekStart.AddDays(-2), 500);

        var review = await Checkins.ReviewAsync(userId);
        Assert.Equal((2, 115), (review.Done, review.FocusMinutes));
        Assert.Equal([new ProjectWeek("Garten", 75, 2)], review.Projects);
    }

    [Fact]
    public async Task Morning_evening_and_week_start_work_as_plain_forms_and_move_only_what_the_person_chose()
    {
        var (userId, client) = await app.SignedInAsync();
        var first = await ItemAsync(userId, "Angebot schreiben", true, 1);
        var second = await ItemAsync(userId, "Beet abstecken", true, 2);
        var third = await ItemAsync(userId, "Keller sichten", true, 3);
        var elsewhere = await ItemAsync(userId, "Liegt in der Woche", false);
        var (strangerId, _) = await app.SignedInAsync("Fremde Person");
        var foreign = await ItemAsync(strangerId, "Fremde Aufgabe", true, 1);

        var page = await client.GetAsync("/morning");
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var html = await page.Content.ReadAsStringAsync();
        var token = TokenPattern().Match(html).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string url, params (string Key, string Value)[] fields)
            => client.PostAsync(url, new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token)).Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));
        async Task<string[]> TodayAsync() => [.. (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Text)];

        Assert.Contains("Wie erholt fühlst du dich?", html, StringComparison.Ordinal);
        Assert.Contains("Angebot schreiben", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Liegt in der Woche", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/morning", new FormUrlEncodedContent(new Dictionary<string, string> { ["recovery"] = "3" }))).StatusCode);
        // Without the answer nothing is saved and nothing moves.
        var refused = await PostAsync("/morning", ($"move_{second}", "parked"));
        Assert.Contains("Tipp zuerst die Frage oben an.", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(["Angebot schreiben", "Beet abstecken", "Keller sichten"], await TodayAsync());

        var saved = await PostAsync("/morning", ("recovery", "4"), ($"move_{second}", "parked"), ($"move_{first}", "today"), ($"move_{third}", "drop"),
            ($"move_{elsewhere}", "parked"), ($"move_{foreign}", "parked"), ("first", third.ToString()));
        Assert.Equal("/coach", saved.Headers.Location!.OriginalString);
        Assert.Equal(["Keller sichten", "Angebot schreiben"], await TodayAsync());
        async Task<string?> PileAsync(Guid owner, Guid id) => await Service<Database>().AsUserAsync(owner, (connection, transaction) => connection.ExecuteScalarAsync<string?>(
            "select case when on_today then 'today' else pile end from items where id = @Id", new { Id = id }, transaction));
        Assert.Equal("parked", await PileAsync(userId, second));
        Assert.Equal("week", await PileAsync(userId, elsewhere));
        Assert.Equal("today", await PileAsync(strangerId, foreign));
        Assert.True((await Checkins.StateAsync(userId)).MorningDone);
        Assert.Contains("Für heute schon beantwortet.", await client.GetStringAsync("/morning"), StringComparison.Ordinal);

        // A "first" that is not on Today changes nothing.
        await PostAsync("/morning", ("recovery", "4"), ("first", elsewhere.ToString()));
        Assert.Equal(["Keller sichten", "Angebot schreiben"], await TodayAsync());

        html = await client.GetStringAsync("/evening");
        Assert.Contains("Morgen früh", html, StringComparison.Ordinal);
        Assert.Contains("zu wenig Schlaf", html, StringComparison.Ordinal);
        refused = await PostAsync("/evening", ("drains", "team"), ("good", "Gelaufen"), ($"move_{first}", "week"));
        var again = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Tipp zuerst die Frage oben an.", again, StringComparison.Ordinal);
        // What was typed stays in the form.
        Assert.Contains(">Gelaufen</textarea>", again, StringComparison.Ordinal);
        Assert.Matches("name=\"drains\" value=\"team\" checked", again);
        await PostAsync("/evening", ("day", "4"), ("drains", "team"), ("drains", "sleep"), ("good", "Gelaufen\nFrüh im Bett"), ($"move_{first}", "week"));
        Assert.Equal(["Keller sichten"], await TodayAsync());
        var evening = (await Checkins.FindAsync(userId, "evening", Service<BerlinClock>().Today))!;
        Assert.Equal((4, "Gelaufen\nFrüh im Bett"), (evening["day"]!.GetValue<int>(), evening["good"]!.GetValue<string>()));
        Assert.Equal(["team", "sleep"], evening["drains"]!.AsArray().Select(n => n!.GetValue<string>()));

        // Week start: numbers, statements, WHO-5 because it is the first time, the goal of the week lands on the lifeline.
        await Service<CompassRepository>().SaveBottleneckAsync(userId, "time", "zu viele Baustellen");
        await Service<CompassRepository>().SaveLevelAsync(userId, "week", "Altes Wochenziel", "Bleibt stehen");
        html = await client.GetStringAsync("/week");
        Assert.Contains("0 Aufgaben erledigt · 0 Min im Fokus", html, StringComparison.Ordinal);
        Assert.Contains("Dein Engpass (Zeit: zu viele Baustellen) ist …", html, StringComparison.Ordinal);
        Assert.Contains("WHO-5", html, StringComparison.Ordinal);
        Assert.Contains(">Altes Wochenziel</textarea>", html, StringComparison.Ordinal);
        refused = await PostAsync("/week", [.. WeekFields(), ("goal", "Zwei Läufe")]);
        again = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Tipp bitte jede Aussage an.", again, StringComparison.Ordinal);
        Assert.Contains(">Zwei Läufe</textarea>", again, StringComparison.Ordinal);
        Assert.Equal(5, Regex.Count(again, "value=\"3\" checked"));
        Assert.False((await Checkins.StateAsync(userId)).WeekStarted);

        var started = await PostAsync("/week", [.. WeekFields(), .. WhoFields("2"), ("bottleneck", "smaller"), ("goal", "Zwei Läufe")]);
        Assert.Equal("/leben", started.Headers.Location!.OriginalString);
        var week = (await Service<CompassRepository>().LifelineAsync(userId)).Single(e => e.Level.Code == "week");
        Assert.Equal(("Zwei Läufe", "Bleibt stehen"), (week.Goal, week.Work));
        Assert.Equal(new CheckinState(true, true, true, true, false, 40), await Checkins.StateAsync(userId));
        html = await client.GetStringAsync("/week");
        Assert.DoesNotContain("WHO-5", html, StringComparison.Ordinal);
        Assert.Contains("Wohlbefinden zuletzt: 40 von 100. Unter 51 lohnt ein genauerer Blick.", html, StringComparison.Ordinal);
        Assert.Contains("Gestartet", await client.GetStringAsync("/leben"), StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/week\"", await client.GetStringAsync("/plan"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_offers_the_checkin_that_fits_the_hour_until_it_is_done()
    {
        var (userId, client) = await app.SignedInAsync();
        // Which check-in fits which hour is checked in the rules test. Here: the page follows that rule for the hour it is now.
        var due = CheckinRules.DueNow(Service<BerlinClock>().MinuteOfDay, false, false);
        var plan = await client.GetStringAsync("/plan");
        Assert.Equal(due == "morning", plan.Contains("href=\"/morning\"", StringComparison.Ordinal));
        Assert.Equal(due == "evening", plan.Contains("href=\"/evening\"", StringComparison.Ordinal));
        Assert.Contains("href=\"/week\"", plan, StringComparison.Ordinal);

        await Checkins.SaveAsync(userId, "morning", Form(("recovery", "3")));
        await Checkins.SaveAsync(userId, "evening", Form(("day", "3")));
        plan = await client.GetStringAsync("/plan");
        Assert.DoesNotContain("href=\"/morning\"", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/evening\"", plan, StringComparison.Ordinal);
    }
}
