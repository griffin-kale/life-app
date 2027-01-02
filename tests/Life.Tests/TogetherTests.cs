using System.Globalization;
using Life.Web.Configuration;
using Life.Web.Core;
using Life.Web.Push;
using Life.Web.Security;
using Life.Web.Settings;
using Life.Web.Together;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Life.Tests;

/// <summary>The page "Wir" (Peter, 2.1.2027): weather with clothes, the shared calendar, what comes up. Invented data only.</summary>
[Collection("app")]
public sealed class TogetherTests(AppFixture app)
{
    private static readonly DateOnly Monday = new(2027, 1, 11);

    private static DateTimeOffset Berlin(DateOnly day, int hour, int minute = 0) => BerlinTime.At(day, hour).AddMinutes(minute).ToUniversalTime();

    /// <summary>Hours that end at 1 to 24 o'clock of the day.</summary>
    private static List<WeatherHour> Hours(DateOnly day, double temperature, Func<int, (double Rain, string Condition)>? wet = null, double wind = 0, double gust = 0)
        => [.. Enumerable.Range(1, 24).Select(h => new WeatherHour(BerlinTime.At(day, 0).AddHours(h), temperature, wet?.Invoke(h).Rain ?? 0, wind, gust, wet?.Invoke(h).Condition ?? "dry"))];

    private const string Calendar = """
        BEGIN:VCALENDAR
        BEGIN:VEVENT
        UID:daily
        DTSTART;TZID=Europe/Berlin:20261201T080000
        DTEND;TZID=Europe/Berlin:20261201T083000
        RRULE:FREQ=DAILY
        SUMMARY:Erfundene Runde
        END:VEVENT
        BEGIN:VEVENT
        UID:one
        DTSTART;TZID=Europe/Berlin:20270111T153000
        DTEND;TZID=Europe/Berlin:20270111T160000
        SUMMARY:Erfundener Arzt <b>
        END:VEVENT
        BEGIN:VEVENT
        UID:trip
        DTSTART;VALUE=DATE:20270115
        DTEND;VALUE=DATE:20270117
        SUMMARY:Erfundener Ausflug
        END:VEVENT
        BEGIN:VEVENT
        UID:far
        DTSTART;VALUE=DATE:20270301
        SUMMARY:Erfundenes Fernes
        END:VEVENT
        END:VCALENDAR
        """;

    private static string Forecast(DateOnly day) => "{\"weather\":[" + string.Join(',', Enumerable.Range(0, 72).Select(h => string.Create(CultureInfo.InvariantCulture,
        $"{{\"timestamp\":\"{BerlinTime.At(day, 0).AddHours(h):yyyy-MM-dd'T'HH:mm:sszzz}\",\"temperature\":-2.4,\"precipitation\":{(h % 24 >= 15 ? "0.5" : "0.0")},\"wind_speed\":null,\"condition\":\"{(h % 24 >= 15 ? "snow" : "dry")}\"}}"))) + "]}";

    [Theory]
    [InlineData(-5, 0, false, false, "Winterjacke, Mütze, Handschuhe")]
    [InlineData(-5, 0, true, true, "Schneehose, Mütze, Handschuhe")]
    [InlineData(4, 6, true, false, "Matschhose, Winterjacke, Mütze")]
    [InlineData(0, 6, false, false, "Winterjacke, Mütze")]
    [InlineData(7, 12, false, false, "Jacke, Pullover")]
    [InlineData(9, 12, true, false, "Regenjacke, Pullover, Gummistiefel")]
    [InlineData(13, 17, false, false, "Dünne Jacke")]
    [InlineData(15, 26, false, false, "T-Shirt, Sonnenhut, Sonnencreme")]
    [InlineData(18, 24, false, false, "T-Shirt")]
    [InlineData(20, 24, true, false, "Regenjacke, Gummistiefel")]
    public void Clothes_follow_the_coldest_hour(double coldest, double warmest, bool wet, bool snow, string expected)
        => Assert.Equal(expected, WeatherRules.Wear(coldest, warmest, wet, snow));

    [Fact]
    public void The_note_names_when_the_rain_begins_or_ends()
    {
        var early = Berlin(Monday, 6);
        string Note(Func<int, (double, string)> wet, double t = 4, double gust = 0) => WeatherRules.Look(Hours(Monday, t, wet, gust: gust), Monday, early)!.Note;
        Assert.Equal("Trocken, bis 4°", Note(_ => (0, "dry")));
        Assert.Equal("Trocken, bis 4°", Note(_ => (0.1, "rain")));
        // Rain outside the day does not count; the hour stamped 15 begins at 14.
        Assert.Equal("Trocken, bis 4°", Note(h => h is < 7 or > 20 ? (2, "rain") : (0, "dry")));
        Assert.Equal("Schnee ab 14 Uhr", Note(h => h >= 15 ? (1, "snow") : (0, "dry"), -2));
        Assert.Equal("Regen bis 10 Uhr", Note(h => h <= 10 ? (1, "rain") : (0, "dry")));
        Assert.Equal("Regen, auch am Abend", Note(_ => (1, "rain")));
        Assert.Equal("Regen ab 14 Uhr, Glätte möglich", Note(h => h >= 15 ? (1, "rain") : (0, "dry"), -1));
        Assert.Equal("Trocken, bis 4°, Sturmböen", Note(_ => (0, "dry"), gust: 70));
    }

    [Fact]
    public void Wind_makes_it_colder_and_only_hours_to_come_count()
    {
        Assert.InRange(WeatherRules.Felt(new WeatherHour(default, 0, 0, 30, 30, "")), -7, -6);
        Assert.Equal(15, WeatherRules.Felt(new WeatherHour(default, 15, 0, 30, 30, "")));
        Assert.Equal("−2°", WeatherRules.Degrees(-2.4));
        Assert.Equal("0°", WeatherRules.Degrees(-0.4));
        var morningRain = Hours(Monday, 4, h => h <= 9 ? (1, "rain") : (0, "dry"));
        Assert.Equal("Winterjacke, Mütze", WeatherRules.Look(morningRain, Monday, Berlin(Monday, 12))!.Wear);
        Assert.Null(WeatherRules.Look(morningRain, Monday.AddDays(1), Berlin(Monday, 12)));
    }

    [Fact]
    public void The_shown_day_turns_at_six_in_the_evening()
    {
        Assert.Equal(Monday, TogetherRules.ShownDay(Berlin(Monday, 17, 59)));
        Assert.Equal(Monday.AddDays(1), TogetherRules.ShownDay(Berlin(Monday, 18)));
        Assert.Equal(Monday, TogetherRules.ShownDay(Berlin(Monday, 0, 30)));
    }

    [Fact]
    public void Appointments_leave_when_they_are_over_and_routine_is_not_coming_up()
    {
        var all = Life.Web.Calendar.ICalendar.Parse(Calendar, Berlin(Monday.AddDays(-1), 0), Berlin(Monday.AddDays(17), 0));
        Assert.Equal(["08:00 Erfundene Runde", "15:30 Erfundener Arzt <b>"], TogetherRules.Day(all, Monday, Berlin(Monday, 7)).Select(l => l.When + " " + l.Title));
        Assert.Equal(["15:30"], TogetherRules.Day(all, Monday, Berlin(Monday, 9)).Select(l => l.When));
        Assert.Empty(TogetherRules.Day(all, Monday, Berlin(Monday, 17)));
        Assert.Equal(new TogetherLine("Fr 15.1.", "Erfundener Ausflug"), Assert.Single(TogetherRules.Soon(all, Monday)));
        // The second of two whole days still stands there, the day after does not.
        Assert.Contains(TogetherRules.Day(all, new DateOnly(2027, 1, 16), Berlin(new DateOnly(2027, 1, 16), 7)), l => l is { When: "", Title: "Erfundener Ausflug" });
        Assert.DoesNotContain(TogetherRules.Day(all, new DateOnly(2027, 1, 17), Berlin(new DateOnly(2027, 1, 17), 7)), l => l.Title == "Erfundener Ausflug");
    }

    [Fact]
    public async Task An_old_answer_counts_as_missing_and_a_failure_keeps_the_last_one()
    {
        var clock = new TestClock { Now = Berlin(Monday, 7) };
        var sources = new FakeTogether { Calendar = Calendar, Weather = Forecast(Monday) };
        var board = new TogetherBoard(sources, new BerlinClock(clock), NullLogger<TogetherBoard>.Instance);
        Assert.True(board.View()!.CalendarMissing);
        await board.RefreshAsync();
        Assert.Equal(new WeatherLook("−2°", "Schneehose, Mütze, Handschuhe", "Schnee ab 14 Uhr"), board.View()!.Weather);

        sources.Down = true;
        clock.Now = clock.Now.AddHours(1);
        await board.RefreshAsync();
        Assert.False(board.View()!.CalendarMissing);
        clock.Now = clock.Now.AddHours(3);
        var late = board.View()!;
        Assert.True(late.CalendarMissing);
        Assert.Null(late.Day);
        Assert.NotNull(late.Weather);

        sources.Down = false;
        sources.Calendar = "BEGIN:VEVENT\nUID:x\nDTSTART:kaputt\nEND:VEVENT";
        await board.RefreshAsync();
        Assert.True(board.View()!.CalendarMissing);
        sources.Calendar = Calendar;
        clock.Now = clock.Now.Add(TogetherBoard.RetryAfter);
        await board.RefreshAsync();
        Assert.False(board.View()!.CalendarMissing);
    }

    [Fact]
    public void The_morning_says_weather_clothes_and_appointments()
    {
        var view = new TogetherView(false, new WeatherLook("−2°", "Schneehose, Mütze", "Schnee ab 14 Uhr"), false, [new("08:00", "A"), new("", "B"), new("10:00", "C"), new("11:00", "D")], false, []);
        Assert.Equal("−2°, Schnee ab 14 Uhr. Schneehose, Mütze. 08:00 A, B, 10:00 C und 1 weitere.", TogetherRules.Morning(view));
        Assert.Null(TogetherRules.Morning(view with { Weather = null, Day = [] }));
        Assert.Null(TogetherRules.Morning(null));
        var plan = PushRules.CorePlan(PushSettings.Default, Monday, PushSettings.Default.MorningAt, new CoreFacts(false, false), 2, "Text");
        Assert.Equal("Text", Assert.Single(plan).Message.Body);
    }

    [Fact]
    public async Task The_start_page_shows_both_sides()
    {
        var start = app.Clock.Now;
        try
        {
            app.Clock.Now = Berlin(Monday, 7);
            app.Together.Calendar = Calendar;
            app.Together.Weather = Forecast(Monday);
            await app.Factory.Services.GetRequiredService<TogetherBoard>().RefreshAsync();
            var (userId, client) = await app.SignedInAsync();
            async Task<string> Get(string path) => await client.GetStringAsync(new Uri(path, UriKind.Relative));

            Assert.DoesNotContain("Schneehose", await Get("/"), StringComparison.Ordinal);
            await app.Factory.Services.GetRequiredService<QuietStore>().SetAsync(userId, true);
            var both = await Get("/");
            Assert.Contains("Schneehose", both, StringComparison.Ordinal);
            Assert.Contains("Erfundener Arzt &lt;b&gt;", both, StringComparison.Ordinal);
            Assert.Contains("aria-current=\"page\">Wir</a>", both, StringComparison.Ordinal);
            var own = await Get("/?show=things");
            Assert.Contains("class=\"slots\"", own, StringComparison.Ordinal);
            Assert.Contains("aria-current=\"page\">Ich</a>", own, StringComparison.Ordinal);

            // Sport comes first while it is due, "Wir" stays one tap away.
            app.Clock.Now = Berlin(Monday, 12, 45);
            Assert.DoesNotContain("Schneehose", await Get("/"), StringComparison.Ordinal);
            Assert.Contains("Schneehose", await Get("/?show=wir"), StringComparison.Ordinal);

            // Nobody sees it without signing in.
            using var stranger = app.CreateClient();
            Assert.DoesNotContain("Schneehose", await (await stranger.GetAsync(new Uri("/?show=wir", UriKind.Relative))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        finally
        {
            app.Together.Calendar = null;
            app.Together.Weather = null;
            app.Clock.Now = start;
        }
    }

    [Theory]
    [InlineData("shared_calendar", "webcal://p12-caldav.icloud.com/published/2/erfunden", true)]
    [InlineData("shared_calendar", "https://p12-caldav.icloud.com/published/2/erfunden", true)]
    [InlineData("shared_calendar", "https://beispiel.invalid/published/2/erfunden", false)]
    [InlineData("shared_calendar", "http://p12-caldav.icloud.com/published/2/erfunden", false)]
    [InlineData("weather_place", "52.52,13.40", true)]
    [InlineData("weather_place", "52.52001,13.40", false)]
    [InlineData("weather_place", "52.52,13.40&x=1", false)]
    public void The_settings_are_checked_and_never_named_with_their_value(string name, string value, bool good)
    {
        var folder = Directory.CreateTempSubdirectory("life-together-").FullName;
        try
        {
            foreach (var needed in new[] { "db_app_connection", "enrollment_code", "anthropic_api_key" })
            {
                File.WriteAllText(Path.Combine(folder, needed), new string('k', 40));
            }

            File.WriteAllText(Path.Combine(folder, name), value + "\n");
            if (good)
            {
                var secrets = SecretFiles.Load(folder);
                Assert.True(secrets.WeatherPlace == value || secrets.SharedCalendar == "https://p12-caldav.icloud.com/published/2/erfunden");
            }
            else
            {
                var error = Assert.Throws<InvalidOperationException>(() => SecretFiles.Load(folder));
                Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
