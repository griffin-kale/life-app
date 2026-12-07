using System.Net;
using Dapper;
using Life.Web.Auth;
using Life.Web.Calendar;
using Life.Web.Configuration;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Life.Tests;

/// <summary>The calendar with invented appointments only. No test talks to iCloud.</summary>
[Collection("app")]
public sealed class CalendarTests(AppFixture app)
{
    private static readonly DateTimeOffset WindowStart = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowEnd = new(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private static string Calendar(params string[] events) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + string.Join("", events) + "END:VCALENDAR\r\n";

    private static string Event(string uid, string start, string end, string summary, params string[] more)
        => $"BEGIN:VEVENT\r\nUID:{uid}\r\n{start}\r\n{end}\r\nSUMMARY:{summary}\r\n{string.Concat(more.Select(m => m + "\r\n"))}END:VEVENT\r\n";

    [Fact]
    public void ICalendar_reads_zones_dates_folds_and_durations()
    {
        var ics = Calendar(
            Event("a", "DTSTART;TZID=Europe/Berlin:20261207T090000", "DTEND;TZID=Europe/Berlin:20261207T100000", "Planung"),
            Event("b", "DTSTART:20261208T140000Z", "DURATION:PT1H30M", "Kaffee\\, Kuchen und", " ein sehr langer", "BEGIN:VALARM", "TRIGGER:-PT15M", "END:VALARM"),
            Event("c", "DTSTART;VALUE=DATE:20261210", "DTEND;VALUE=DATE:20261212", "Urlaub"),
            Event("d", "DTSTART;TZID=Europe/Berlin:20261209T090000", "DTEND;TZID=Europe/Berlin:20261209T100000", "Abgesagt", "STATUS:CANCELLED"),
            Event("e", "DTSTART;TZID=Europe/Berlin:20261101T090000", "DTEND;TZID=Europe/Berlin:20261101T100000", "Vorbei"));
        var all = ICalendar.Parse(ics, WindowStart, WindowEnd);
        Assert.Equal(["a", "b", "c"], all.Select(o => o.Uid));
        Assert.Equal((new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero)), (all[0].Start, all[0].End));
        // The folded continuation starts with one space that belongs to the fold.
        Assert.Equal(("Kaffee, Kuchen undein sehr langer", new DateTimeOffset(2026, 12, 8, 15, 30, 0, TimeSpan.Zero)), (all[1].Title, all[1].End));
        Assert.Equal((true, new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero)), (all[2].AllDay, all[2].End));
    }

    [Fact]
    public void ICalendar_repeats_with_exceptions_and_moved_dates()
    {
        var weekly = Calendar(
            Event("w", "DTSTART;TZID=Europe/Berlin:20261207T090000", "DTEND;TZID=Europe/Berlin:20261207T093000", "Jour fixe",
                "RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=5", "EXDATE;TZID=Europe/Berlin:20261209T090000"),
            Event("w", "DTSTART;TZID=Europe/Berlin:20261214T150000", "DTEND;TZID=Europe/Berlin:20261214T153000", "Jour fixe verschoben",
                "RECURRENCE-ID;TZID=Europe/Berlin:20261214T090000"));
        var occurrences = ICalendar.Parse(weekly, WindowStart, WindowEnd).OrderBy(o => o.Start).ToList();
        Assert.Equal(
            ["2026-12-07 08:00 Jour fixe", "2026-12-14 14:00 Jour fixe verschoben", "2026-12-16 08:00 Jour fixe"],
            occurrences.Select(o => $"{o.Start.UtcDateTime:yyyy-MM-dd HH:mm} {o.Title}"));

        var monthly = Calendar(Event("m", "DTSTART;TZID=Europe/Berlin:20260130T180000", "DTEND;TZID=Europe/Berlin:20260130T190000", "Letzter Freitag", "RRULE:FREQ=MONTHLY;BYDAY=-1FR"));
        Assert.Equal([new DateTime(2026, 12, 25, 17, 0, 0)], ICalendar.Parse(monthly, WindowStart, new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)).Select(o => o.Start.UtcDateTime));

        var daily = Calendar(Event("d", "DTSTART;TZID=Europe/Berlin:20150101T070000", "DTEND;TZID=Europe/Berlin:20150101T071500", "Seit Jahren", "RRULE:FREQ=DAILY;INTERVAL=2"));
        var days = ICalendar.Parse(daily, WindowStart, new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(3, days.Count);
        Assert.All(days, d => Assert.Equal(6, d.Start.UtcDateTime.Hour));

        var until = Calendar(Event("u", "DTSTART;TZID=Europe/Berlin:20261207T120000", "DTEND;TZID=Europe/Berlin:20261207T130000", "Bis Mittwoch", "RRULE:FREQ=DAILY;UNTIL=20261209T110000Z"));
        Assert.Equal(3, ICalendar.Parse(until, WindowStart, WindowEnd).Count);

        // Summer time: 9 o'clock Berlin is 8 UTC in March before the change and 7 UTC after it.
        var spring = Calendar(Event("s", "DTSTART;TZID=Europe/Berlin:20260323T090000", "DTEND;TZID=Europe/Berlin:20260323T100000", "Wöchentlich", "RRULE:FREQ=WEEKLY"));
        Assert.Equal([8, 7], ICalendar.Parse(spring, new DateTimeOffset(2026, 3, 22, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero)).Select(o => o.Start.UtcDateTime.Hour));

        var birthday = Calendar(Event("y", "DTSTART;VALUE=DATE:19900229", "DTEND;VALUE=DATE:19900301", "Geburtstag", "RRULE:FREQ=YEARLY"));
        Assert.Empty(ICalendar.Parse(birthday.Replace("19900229", "19920229", StringComparison.Ordinal).Replace("19900301", "19920301", StringComparison.Ordinal), new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 3, 31, 0, 0, 0, TimeSpan.Zero)));
        Assert.Empty(ICalendar.Parse("kein Kalender", WindowStart, WindowEnd));
    }

    [Fact]
    public void Rules_guard_the_host_and_what_Claude_may_learn()
    {
        Assert.True(CalendarRules.HostAllowed("https://p23-caldav.icloud.com/123/calendars/home/"));
        Assert.True(CalendarRules.HostAllowed("https://caldav.icloud.com/"));
        string[] refused = ["http://caldav.icloud.com/", "https://caldav.icloud.com.evil.test/", "https://evil.test/", "https://user@caldav.icloud.com/", "https://caldav.icloud.com:8443/", "not a url"];
        Assert.All(refused, address => Assert.False(CalendarRules.HostAllowed(address)));
        string[] names = ["Familie Beispiel", "Arbeit", "Privat"];
        Assert.Equal(["family", "work", "private"], names.Select(CalendarRules.GuessKind));

        var day = new DateOnly(2026, 12, 7);
        Appointment At(int fromHour, int toHour, string title, string kind = "private") => new(new DateTimeOffset(2026, 12, 7, fromHour - 1, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 7, toHour - 1, 0, 0, TimeSpan.Zero), false, title, kind);
        Appointment[] appointments =
        [
            At(9, 10, "Zahnarzt Dr. Erfunden"), At(9, 11, "Essen mit Anna Fremd", "work"), At(14, 15, "Kita-Fest", "family"),
            new(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero), true, "Urlaubstag", "private"),
        ];
        var plan = CalendarRules.Plan(appointments, day);
        Assert.Equal(["08:00–09:00 free", "09:00–10:00 private", "09:00–11:00 work", "11:00–14:00 free", "14:00–15:00 family", "15:00–19:00 free"],
            plan.Slots.Select(s => $"{CalendarRules.Clock(s.From)}–{CalendarRules.Clock(s.To)} {s.Kind}"));
        Assert.Equal(60 + 180 + 240, plan.Free);
        Assert.Equal(plan.Free, CalendarRules.FreeMinutes(plan.Slots));
        Assert.Single(plan.AllDay);

        Assert.Equal("Termin privat", CalendarRules.SafeTitle("Zahnarzt Dr. Erfunden", []));
        Assert.Equal("Essen mit jemandem", CalendarRules.SafeTitle("Essen mit Anna Fremd", []));
        Assert.Equal("Essen mit Erika Beispiel", CalendarRules.SafeTitle("Essen mit Erika Beispiel", ["Erika Beispiel"]));
        var lines = string.Join('\n', CalendarRules.CoachLines(appointments, day, 12 * 60, []));
        Assert.Contains("Familie (geschützt, nichts hineinplanen)", lines, StringComparison.Ordinal);
        Assert.DoesNotContain("Kita", lines, StringComparison.Ordinal);
        Assert.DoesNotContain("Anna", lines, StringComparison.Ordinal);
        Assert.DoesNotContain("2026", lines, StringComparison.Ordinal);
        Assert.Contains("12:00–14:00", lines, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_both_files_the_calendar_stays_hidden()
    {
        var directory = Directory.CreateTempSubdirectory("life-icloud-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "db_app_connection"), "Host=localhost;Database=invented;Username=invented;Password=" + new string('a', 32));
            File.WriteAllText(Path.Combine(directory, "enrollment_code"), new string('b', 40));
            File.WriteAllText(Path.Combine(directory, "anthropic_api_key"), new string('c', 40));
            Assert.Null(SecretFiles.Load(directory).ICloud);
            File.WriteAllText(Path.Combine(directory, "icloud_user"), "erfunden@beispiel.invalid");
            Assert.Contains("icloud_app_password", Assert.Throws<InvalidOperationException>(() => SecretFiles.Load(directory)).Message, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(directory, "icloud_app_password"), "geheim");
            var error = Assert.Throws<InvalidOperationException>(() => SecretFiles.Load(directory)).Message;
            Assert.Contains("icloud_app_password", error, StringComparison.Ordinal);
            Assert.DoesNotContain("geheim", error, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(directory, "icloud_app_password"), "abcd-efgh-ijkl-mnop");
            var icloud = SecretFiles.Load(directory).ICloud;
            Assert.NotNull(icloud);
            Assert.DoesNotContain("abcd", icloud.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>The person who set Life up. Row security keeps the app from naming one, so the superuser does it once.</summary>
    private async Task<(Guid Owner, HttpClient Client)> OwnerAsync()
    {
        await using var admin = new NpgsqlConnection(app.AdminDatabaseConnection);
        var owner = await admin.ExecuteScalarAsync<Guid?>("select owner_id from setup_state");
        if (owner is null)
        {
            var (userId, client) = await app.SignedInAsync("Inhaberin");
            await admin.ExecuteAsync("update setup_state set claimed_at = coalesce(claimed_at, now()), owner_id = @Id", new { Id = userId });
            return (userId, client);
        }

        var signed = app.CreateClient();
        signed.DefaultRequestHeaders.Add("Cookie", $"{SessionStore.CookieName}={await Service<SessionStore>().StartAsync(owner.Value)}");
        return (owner.Value, signed);
    }

    [Fact]
    public async Task Sync_keeps_the_window_only_for_the_owner_and_notes_failures()
    {
        var (owner, client) = await OwnerAsync();
        var (stranger, strangerClient) = await app.SignedInAsync();
        var calendar = Service<CalendarRepository>();
        var today = Service<BerlinClock>().Today;
        string Local(DateOnly day, int hour) => $"{day:yyyyMMdd}T{hour:00}0000";
        app.CalDav.Failure = null;
        app.CalDav.Calendars = [new("https://p1-caldav.icloud.com/1/calendars/home/", "Familie", "#FF0000"), new("https://p1-caldav.icloud.com/1/calendars/work/", "Arbeit", "")];
        app.CalDav.Events["https://p1-caldav.icloud.com/1/calendars/home/"] = [Calendar(Event("f1", $"DTSTART;TZID=Europe/Berlin:{Local(today, 15)}", $"DTEND;TZID=Europe/Berlin:{Local(today, 16)}", "Schwimmen"))];
        app.CalDav.Events["https://p1-caldav.icloud.com/1/calendars/work/"] = [Calendar(Event("w1", $"DTSTART;TZID=Europe/Berlin:{Local(today, 9)}", $"DTEND;TZID=Europe/Berlin:{Local(today, 11)}", "Workshop"), Event("w2", $"DTSTART;TZID=Europe/Berlin:{Local(today.AddDays(30), 9)}", $"DTEND;TZID=Europe/Berlin:{Local(today.AddDays(30), 10)}", "Zu weit"))];

        Assert.Equal("Der Kalender ist nicht eingerichtet.", await calendar.SyncAsync(stranger));
        Assert.Null(await calendar.SyncAsync(owner));
        var status = await calendar.StatusAsync(owner);
        Assert.True(status.Available);
        Assert.Equal(["family", "work"], status.Calendars.Select(c => c.Kind));
        Assert.Equal(["Workshop", "Schwimmen"], status.Today!.Slots.Where(s => s.Kind != "free").Select(s => s.Title));
        Assert.False((await calendar.StatusAsync(stranger)).Available);
        Assert.Empty((await calendar.StatusAsync(stranger)).Calendars);

        Assert.Equal(1, await calendar.SetShownAsync(owner, "https://p1-caldav.icloud.com/1/calendars/work/", false));
        Assert.Equal(["Schwimmen"], (await calendar.AppointmentsAsync(owner, today, 1)).Select(a => a.Title));
        Assert.Equal(0, await calendar.SetKindAsync(owner, "https://p1-caldav.icloud.com/1/calendars/home/", "secret"));

        // A calendar gone at iCloud goes in Life with its appointments.
        app.CalDav.Calendars = [new("https://p1-caldav.icloud.com/1/calendars/home/", "Familie", "#FF0000")];
        Assert.Null(await calendar.SyncAsync(owner));
        Assert.Single((await calendar.StatusAsync(owner)).Calendars);

        app.CalDav.Failure = "Kalender: iCloud lehnt die Anmeldung ab. App-spezifisches Passwort prüfen.";
        Assert.StartsWith("Kalender: iCloud lehnt", await calendar.SyncAsync(owner), StringComparison.Ordinal);
        Assert.StartsWith("Kalender: iCloud lehnt", (await calendar.StatusAsync(owner)).Error, StringComparison.Ordinal);
        app.CalDav.Failure = null;

        var page = await client.GetStringAsync(new Uri("/calendar", UriKind.Relative));
        Assert.Contains("Schwimmen", page, StringComparison.Ordinal);
        Assert.Contains("Jetzt abgleichen", page, StringComparison.Ordinal);
        var other = await strangerClient.GetAsync(new Uri("/calendar", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Contains("nicht eingerichtet", await other.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public void ICloud_XML_with_a_DTD_is_refused()
    {
        var bomb = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY a \"aaaa\">]><d:multistatus xmlns:d=\"DAV:\">&a;</d:multistatus>"u8.ToArray();
        Assert.Throws<CalendarException>(() => ICloudCalDav.ReadXml(bomb));
        Assert.Equal("multistatus", ICloudCalDav.ReadXml("<d:multistatus xmlns:d=\"DAV:\"/>"u8.ToArray()).Root!.Name.LocalName);
    }
}
