using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Projects;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

[Collection("app")]
public sealed partial class ProjectTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private ProjectRepository Projects => Service<ProjectRepository>();

    private async Task<Guid> ItemAsync(Guid userId, string text, string pile = "week", Guid? projectId = null, bool onToday = false)
    {
        var id = Guid.NewGuid();
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into items (id, user_id, text, status, category, pile, project_id, on_today, today_rank) values (@Id, @UserId, @Text, 'sorted', 'task', @Pile, @ProjectId, @OnToday, case when @OnToday then 1 end)",
            new { Id = id, UserId = userId, Text = text, Pile = onToday ? "now" : pile, ProjectId = projectId, OnToday = onToday }, transaction));
        return id;
    }

    private Task<string?> PileAsync(Guid userId, Guid id)
        => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<string?>("select pile from items where id = @Id", new { Id = id }, transaction));

    [Theory]
    [InlineData(45, "45 Min")]
    [InlineData(60, "1 h")]
    [InlineData(210, "3,5 h")]
    [InlineData(-5, "0 Min")]
    public void Durations_read_like_a_person_says_them(double minutes, string expected) => Assert.Equal(expected, ProjectRules.Duration(minutes));

    [Fact]
    public void Rules_for_hours_clock_and_stopwatch()
    {
        Assert.Equal(3.5m, ProjectRules.Hours(3.4m));
        Assert.Null(ProjectRules.Hours(0.2m));
        Assert.Null(ProjectRules.Hours(41));
        Assert.Equal("5:09", ProjectRules.Clock(309));
        Assert.Equal("1:05:09", ProjectRules.Clock(3909));
        var start = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
        Assert.Equal(1500, ProjectRules.StopwatchSeconds(start, 300, null, start.AddMinutes(30)));
        Assert.Equal(900, ProjectRules.StopwatchSeconds(start, 300, start.AddMinutes(20), start.AddHours(5)));
        Assert.Equal(ProjectRules.LimitMessage, ProjectRules.StatusChangeError("active", 3));
        Assert.Null(ProjectRules.StatusChangeError("active", 2));
        Assert.NotNull(ProjectRules.StatusChangeError("deleted", 0));
    }

    [Fact]
    public async Task At_most_three_projects_are_active_and_a_fourth_comes_in_only_by_swapping()
    {
        var (userId, _) = await app.SignedInAsync();
        var a = await Projects.CreateAsync(userId, "  Garten \t umbauen ", "time", 4, "Beet abstecken");
        var b = await Projects.CreateAsync(userId, "Keller", "nonsense", 2.2m, null);
        var c = await Projects.CreateAsync(userId, "Fitness", "body", null, null);

        var limit = await Assert.ThrowsAsync<ProjectRuleException>(() => Projects.CreateAsync(userId, "Viertes", "work", 4, null));
        Assert.Equal(ProjectRules.LimitMessage, limit.Message);
        var d = await Projects.CreateAsync(userId, "Viertes", "work", 4, null, active: false);
        await Assert.ThrowsAsync<ProjectRuleException>(() => Projects.ChangeAsync(userId, d, new ProjectChange(Status: "active")));
        await Assert.ThrowsAsync<ProjectRuleException>(() => Projects.CreateAsync(userId, "x", "work", 4, null, active: false));
        await Assert.ThrowsAsync<ProjectRuleException>(() => Projects.CreateAsync(userId, "Zu viel", "work", 99, null, active: false));

        var list = await Projects.ListAsync(userId);
        Assert.Equal("Garten umbauen", list.Single(p => p.Id == a).Name);
        Assert.Equal(("work", 2.0m), (list.Single(p => p.Id == b).Area, list.Single(p => p.Id == b).HoursPerWeek));
        Assert.Equal(3, list.Count(p => p.Status == "active"));

        // Swapping: items of the leaving project leave week and suggestions, the person's own list for today stays.
        var inWeek = await ItemAsync(userId, "Kellerregal", "week", b);
        var mine = await ItemAsync(userId, "Keller heute", projectId: b, onToday: true);
        var parkedOfD = await ItemAsync(userId, "Viertes anfangen", "parked", d);
        await Assert.ThrowsAsync<ProjectRuleException>(() => Projects.SwapAsync(userId, d, b, "done"));
        await Assert.ThrowsAsync<ProjectRuleException>(() => Projects.SwapAsync(userId, a, b, "parked"));
        await Assert.ThrowsAsync<ProjectRuleException>(() => Projects.SwapAsync(userId, d, d, "parked"));
        Assert.True(await Projects.SwapAsync(userId, d, b, "parked"));

        list = await Projects.ListAsync(userId);
        Assert.Equal("parked", list.Single(p => p.Id == b).Status);
        Assert.Equal("active", list.Single(p => p.Id == d).Status);
        Assert.Equal(3, list.Count(p => p.Status == "active"));
        Assert.Equal("parked", await PileAsync(userId, inWeek));
        Assert.Equal("week", await PileAsync(userId, parkedOfD));
        Assert.Contains(mine, (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Id));

        // Handing over moves open items to delegate; finishing frees a place.
        Assert.True(await Projects.ChangeAsync(userId, c, new ProjectChange(Status: "done")));
        Assert.True(await Projects.ChangeAsync(userId, b, new ProjectChange(Status: "active")));
        Assert.Equal("week", await PileAsync(userId, inWeek));
        Assert.True(await Projects.ChangeAsync(userId, b, new ProjectChange(Status: "handed_over", HandedTo: " Jemand ")));
        Assert.Equal("delegate", await PileAsync(userId, inWeek));
    }

    [Fact]
    public async Task The_database_itself_refuses_a_fourth_active_project()
    {
        var (userId, _) = await app.SignedInAsync();
        foreach (var name in new[] { "Eins", "Zwei", "Drei" })
        {
            await Projects.CreateAsync(userId, name, "work", 4, null);
        }

        // Straight past the app's own check: the trigger still holds the limit.
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Service<Database>().AsUserAsync(userId, (connection, transaction) =>
            connection.ExecuteAsync("insert into projects (user_id, name, status) values (@UserId, 'Vier', 'active')", new { UserId = userId }, transaction)));
        Assert.Equal("LF001", error.SqlState);
        var parked = await Projects.CreateAsync(userId, "Vier", "work", 4, null, active: false);
        error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Service<Database>().AsUserAsync(userId, (connection, transaction) =>
            connection.ExecuteAsync("update projects set status = 'active' where id = @Id", new { Id = parked }, transaction)));
        Assert.Equal("LF001", error.SqlState);

        // Two requests at the same moment cannot both slip under the limit.
        var (otherId, _) = await app.SignedInAsync();
        await Projects.CreateAsync(otherId, "Eins", "work", 4, null);
        await Projects.CreateAsync(otherId, "Zwei", "work", 4, null);
        var race = await Task.WhenAll(Enumerable.Range(0, 6).Select(async n =>
        {
            try
            {
                await Projects.CreateAsync(otherId, $"Rennen {n}", "work", 4, null);
                return true;
            }
            catch (ProjectRuleException)
            {
                return false;
            }
        }));
        Assert.Equal(1, race.Count(won => won));
        Assert.Equal(3, (await Projects.ListAsync(otherId)).Count(p => p.Status == "active"));
    }

    [Fact]
    public async Task The_stopwatch_counts_real_time_without_pauses_for_the_tasks_project()
    {
        var (userId, _) = await app.SignedInAsync();
        var focus = Service<FocusRepository>();
        var project = await Projects.CreateAsync(userId, "Garten", "time", 4, null);
        var task = await ItemAsync(userId, "Beet umgraben", projectId: project, onToday: true);
        var other = await ItemAsync(userId, "Etwas anderes", onToday: true);
        // Wednesday 10:00 in Berlin of this week, so the 65 minutes never cross into the next week.
        var original = app.Clock.Now;
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var localNow = TimeZoneInfo.ConvertTime(original, berlin).DateTime;
        var wednesday = localNow.Date.AddDays(-(((int)localNow.DayOfWeek + 6) % 7) + 2).AddHours(10);
        var start = new DateTimeOffset(wednesday, berlin.GetUtcOffset(wednesday)).ToUniversalTime();
        app.Clock.Now = start;
        try
        {
            Assert.True(await focus.StartAsync(userId, task));
            Assert.False(await focus.StartAsync(userId, other));
            app.Clock.Now = start.AddMinutes(30);
            Assert.True(await focus.PauseAsync(userId, pause: true));
            Assert.False(await focus.PauseAsync(userId, pause: true));
            app.Clock.Now = start.AddMinutes(50);
            var paused = (await focus.RunningAsync(userId))!;
            Assert.True(paused.Paused);
            Assert.Equal(30 * 60, Math.Round(paused.SecondsAt(app.Clock.Now)));
            Assert.Equal("Garten", paused.ProjectName);
            Assert.True(await focus.PauseAsync(userId, pause: false));
            app.Clock.Now = start.AddMinutes(65);
            Assert.Equal(45 * 60, Math.Round((await focus.RunningAsync(userId))!.SecondsAt(app.Clock.Now)));

            Assert.Equal(45, (await Projects.ListAsync(userId)).Single().MinutesThisWeek);
            Assert.Equal(45, await focus.StopAsync(userId, markDone: true));
            Assert.Null(await focus.RunningAsync(userId));
            Assert.Null(await focus.StopAsync(userId));
            Assert.Equal(45, (await Projects.ListAsync(userId)).Single().MinutesThisWeek);
            Assert.DoesNotContain(task, (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Id));
            Assert.Equal("done", (await Service<ItemRepository>().FindAsync(userId, task))!.Status);

            // A forgotten stopwatch ends itself after sixteen hours and never blocks a new start.
            app.Clock.Now = start.AddHours(2);
            Assert.True(await focus.StartAsync(userId, other));
            app.Clock.Now = start.AddHours(30);
            var third = await ItemAsync(userId, "Am nächsten Tag", onToday: true);
            Assert.True(await focus.StartAsync(userId, third));
            Assert.Equal(16 * 60, await Service<Database>().AsUserAsync(userId, (connection, transaction) =>
                connection.QuerySingleAsync<int>("select minutes from focus_blocks where item_id = @Id", new { Id = other }, transaction)));
            await focus.StopAsync(userId);

            // The database itself allows only one running block per person.
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
                "insert into focus_blocks (user_id, title, started_at) values (@UserId, 'a', now()), (@UserId, 'b', now())", new { UserId = userId }, transaction)));
        }
        finally
        {
            app.Clock.Now = original;
        }
    }

    [Fact]
    public async Task Claude_puts_a_task_into_an_active_project_and_the_run_knows_the_projects_by_pseudonym()
    {
        var (userId, _) = await app.SignedInAsync();
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, 'Musterwerk', 'company', 'manual')", new { UserId = userId }, transaction));
        var first = await Projects.CreateAsync(userId, "Angebot Musterwerk", "work", 6, "Zahlen prüfen");
        var second = await Projects.CreateAsync(userId, "Garten", "time", 2, null);
        var parked = await Projects.CreateAsync(userId, "Ruht gerade", "time", 2, null, active: false);
        Assert.True(await Service<TodayRepository>().AddAsync(userId, "Rasen mähen"));
        var captured = (await Service<TodayRepository>().OpenAsync(userId))[^1].Id;

        var seen = "";
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            return new JsonObject { ["category"] = "task", ["project"] = 2 };
        };
        await Service<ItemSorter>().SortAsync(userId, captured);
        Assert.Contains("1. Angebot [Firma 1] (nächster Schritt: Zahlen prüfen)", seen, StringComparison.Ordinal);
        Assert.Contains("2. Garten", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Ruht gerade", seen, StringComparison.Ordinal);
        Assert.Equal(second, (await Service<ItemRepository>().FindAsync(userId, captured))!.ProjectId);

        // A number outside the list is ignored, and an item of a parked project stays out of the run.
        Assert.True(await Service<TodayRepository>().AddAsync(userId, "Ohne Projekt"));
        var loose = (await Service<TodayRepository>().OpenAsync(userId))[^1].Id;
        app.Claude.Answer = _ => new JsonObject { ["category"] = "task", ["project"] = 7 };
        await Service<ItemSorter>().SortAsync(userId, loose);
        Assert.Null((await Service<ItemRepository>().FindAsync(userId, loose))!.ProjectId);

        await ItemAsync(userId, "Gehört zum ruhenden Projekt", "parked", parked);
        await ItemAsync(userId, "Zahlen vom Musterwerk prüfen", "week", first);
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            return [];
        };
        await Service<PileSorter>().RunAsync(userId, SortMode.Day);
        Assert.Contains("- Angebot [Firma 1]: 0 von 6.0 Stunden diese Woche | nächster Schritt: Zahlen prüfen", seen, StringComparison.Ordinal);
        Assert.Contains("| Projekt: Angebot [Firma 1] |", seen, StringComparison.Ordinal);
        Assert.Contains("| Projekt: keins (Nebenbei) |", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("ruhenden Projekt", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Musterwerk", seen, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pages_for_projects_and_focus_work_without_script_and_stay_closed_to_others()
    {
        var (userId, client) = await app.SignedInAsync();
        var page = await client.GetAsync("/projects");
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string url, params (string Key, string Value)[] fields)
            => client.PostAsync(url, new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token)).ToDictionary(f => f.Key, f => f.Value)));

        var created = await PostAsync("/projects", ("name", "Garten"), ("area", "time"), ("hours", "2"));
        var projectUrl = created.Headers.Location!.OriginalString;
        Assert.StartsWith("/project/", projectUrl, StringComparison.Ordinal);
        Assert.Contains("0 Min von 2 h diese Woche", await client.GetStringAsync(projectUrl), StringComparison.Ordinal);

        // "3,5" is three and a half hours, never thirty-five.
        await PostAsync(projectUrl + "?handler=Save", ("name", "Garten"), ("nextStep", "Beet abstecken"), ("hours", "3,5"), ("percent", "40"));
        var project = (await Projects.ListAsync(userId)).Single();
        Assert.Equal((3.5m, "Beet abstecken", 40), (project.HoursPerWeek, project.NextStep, project.Percent));
        var refused = await PostAsync(projectUrl + "?handler=Save", ("name", "Garten"), ("nextStep", ""), ("hours", "viel"), ("percent", ""));
        Assert.Contains("Stunden pro Woche: zwischen 0,5 und 40.", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var task = await ItemAsync(userId, "Beet abstecken gehen", projectId: project.Id, onToday: true);
        await PostAsync("/focus?handler=Start", ("itemId", task.ToString()));
        var focus = await client.GetAsync("/focus");
        var html = await focus.Content.ReadAsStringAsync();
        Assert.Contains("Beet abstecken gehen", html, StringComparison.Ordinal);
        Assert.Contains("role=\"timer\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"focus\"", html, StringComparison.Ordinal);
        var nonce = Regex.Match(focus.Headers.GetValues("Content-Security-Policy").Single(), "'nonce-([^']+)'").Groups[1].Value;
        Assert.Matches("<script src=\"/js/stopwatch\\.js\\?v=[^\"]+\" nonce=\"" + Regex.Escape(nonce) + "\"></script>", html);
        Assert.Contains("href=\"/focus\">läuft</a>", await client.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("Fokus läuft", await client.GetStringAsync("/plan"), StringComparison.Ordinal);

        await PostAsync("/focus?handler=Done");
        Assert.DoesNotContain("läuft", await client.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("<summary>1 erledigt</summary>", await client.GetStringAsync("/"), StringComparison.Ordinal);

        var (strangerId, stranger) = await app.SignedInAsync("Fremde Person");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(projectUrl)).StatusCode);
        Assert.False(await Projects.ChangeAsync(strangerId, project.Id, new ProjectChange(Name: "Gekapert")));
        Assert.False(await Projects.AssignItemAsync(strangerId, task, project.Id));
        var strangersItem = await ItemAsync(strangerId, "Fremde Aufgabe");
        Assert.False(await Projects.AssignItemAsync(strangerId, strangersItem, project.Id));
        Assert.False(await Service<FocusRepository>().StartAsync(strangerId, task));
        Assert.Equal("Garten", (await Projects.ListAsync(userId)).Single().Name);
    }
}
