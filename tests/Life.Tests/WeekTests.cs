using Dapper;
using Life.Web.Auth;
using Life.Web.Calendar;
using Life.Web.Data;
using Life.Web.Security;
using Life.Web.Week;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Life.Tests;

/// <summary>The week view with invented days only.</summary>
[Collection("app")]
public sealed class WeekTests(AppFixture app)
{
    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    [Fact]
    public void Rhythms_count_days_and_say_it_kindly()
    {
        var monday = new DateOnly(2026, 12, 7);
        Assert.Equal(monday, WeekRules.Monday(new DateOnly(2026, 12, 13)));
        Assert.Equal(monday, WeekRules.Monday(monday));
        var days = WeekRules.Days(monday);
        var rhythms = WeekRules.Rhythms(new RhythmInput(days, new Dictionary<DateOnly, int> { [monday] = 2, [monday.AddDays(2)] = 1 }, [monday.AddDays(1)], 1, 3, 45,
            [monday, monday], [], [monday.AddDays(6)]));
        Assert.Equal(["Erledigt", "Bewegung", "Ruhe", "Menschen", "Geld"], rhythms.Select(r => r.Name));
        Assert.Equal("3 Aufgaben an 2 Tagen", rhythms[0].Text);
        Assert.Equal([true, false, true, false, false, false, false], rhythms[0].On);
        Assert.Equal("Kraft 1 von 3 · 45 Min. Ausdauer", rhythms[1].Text);
        Assert.Equal("an 1 Tag, Ziel jeden Tag fünf Minuten", rhythms[2].Text);
        Assert.Equal("Eine kurze Nachricht zählt schon", rhythms[3].Text);
        Assert.True(rhythms[4].On[6]);
        int[] lengths = [45, 60, 150];
        Assert.Equal(["45 min", "1 h", "2 h 30"], lengths.Select(WeekRules.Duration));

        Appointment[] appointments = [new(new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero), false, "Workshop", "work")];
        var week = WeekRules.Calendar(appointments, monday);
        Assert.Equal([660, 540, 660, 660, 660, 660, 660], week.Select(d => d.Free));
        Assert.Equal(("Di", "Workshop"), (week[1].Abbreviation, week[1].Busy.Single().Title));
    }

    [Fact]
    public async Task The_week_gathers_the_persons_own_days()
    {
        var (userId, client) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync();
        var today = Service<BerlinClock>().Today;
        await Service<Database>().AsUserAsync(userId, async (connection, transaction) =>
        {
            var args = new { UserId = userId, Day = today.ToDateTime(TimeOnly.MinValue), Done = CalendarRepository.DayStart(today).AddHours(10) };
            await connection.ExecuteAsync("insert into items (user_id, text, status, done_at) values (@UserId, 'Erledigt', 'done', @Done)", args, transaction);
            await connection.ExecuteAsync("insert into workouts (user_id, external_id, day, kind, minutes, zone2_minutes) values (@UserId, 'x', @Day, 'zone2', 30, 30)", args, transaction);
            await connection.ExecuteAsync("insert into rest_sessions (user_id, day, kind, seconds) values (@UserId, @Day, 'breath', 300)", args, transaction);
            await connection.ExecuteAsync("insert into money_bookings (user_id, day, cents, text) values (@UserId, @Day, 250, 'Bäcker')", args, transaction);
            return 0;
        });

        var view = await Service<WeekRepository>().WeekAsync(userId);
        var index = today.DayNumber - view.Monday.DayNumber;
        Assert.Equal([true, true, true, false, true], view.Rhythms.Select(r => r.On[index]));
        Assert.Contains("30 Min. Ausdauer", view.Rhythms[1].Text, StringComparison.Ordinal);
        Assert.All((await Service<WeekRepository>().WeekAsync(stranger)).Rhythms, r => Assert.DoesNotContain(true, r.On));

        // Calendar rows alone do not make a calendar: only the person who set Life up has the access.
        await Service<Database>().AsUserAsync(stranger, (connection, transaction) => connection.ExecuteAsync(
            "insert into calendars (user_id, href, name, kind) values (@UserId, 'https://p1-caldav.icloud.com/x/', 'Fremd', 'private')", new { UserId = stranger }, transaction));
        Assert.False((await Service<WeekRepository>().WeekAsync(stranger)).HasCalendar);
        Assert.False(view.HasCalendar);
        Assert.Empty(view.Days);

        var page = await client.GetStringAsync(new Uri("/days?day=1999-01-01", UriKind.Relative));
        Assert.Contains("Mit dem iCloud-Kalender", page, StringComparison.Ordinal);
        Assert.Contains("Rhythmen · gezählt pro Woche", page, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Erledigt: an 1 von 7 Tagen\"", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/days\"", await client.GetStringAsync(new Uri("/plan", UriKind.Relative)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_a_calendar_the_week_shows_each_day()
    {
        await using var admin = new NpgsqlConnection(app.AdminDatabaseConnection);
        var owner = await admin.ExecuteScalarAsync<Guid?>("select owner_id from setup_state");
        if (owner is null)
        {
            owner = (await app.SignedInAsync("Inhaberin")).UserId;
            await admin.ExecuteAsync("update setup_state set claimed_at = coalesce(claimed_at, now()), owner_id = @Id", new { Id = owner });
        }

        var today = Service<BerlinClock>().Today;
        app.CalDav.Failure = null;
        app.CalDav.Calendars = [new("https://p2-caldav.icloud.com/2/calendars/week/", "Woche", "")];
        app.CalDav.Events["https://p2-caldav.icloud.com/2/calendars/week/"] =
            [$"BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:wk\r\nDTSTART;TZID=Europe/Berlin:{today:yyyyMMdd}T100000\r\nDTEND;TZID=Europe/Berlin:{today:yyyyMMdd}T120000\r\nSUMMARY:Planungsrunde\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n"];
        Assert.Null(await Service<CalendarRepository>().SyncAsync(owner.Value));
        var view = await Service<WeekRepository>().WeekAsync(owner.Value);
        Assert.True(view.HasCalendar);
        var day = view.Days.Single(d => d.Day == today);
        Assert.Equal(("Planungsrunde", 660 - 120), (day.Busy.Single().Title, day.Free));

        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionStore.CookieName}={await Service<SessionStore>().StartAsync(owner.Value)}");
        var page = await client.GetStringAsync(new Uri("/days", UriKind.Relative));
        Assert.Contains("Planungsrunde", page, StringComparison.Ordinal);
        Assert.Contains("aria-current=\"page\"", page, StringComparison.Ordinal);
    }
}
