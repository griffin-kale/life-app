using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Life.Web.Core;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Push;
using Life.Web.Settings;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>The core for 2027 (Peter, 26.12.2026): three things, sport, evening routine, the hour on Sunday, the Ponyhof list. Invented data only.</summary>
[Collection("app")]
public sealed partial class CoreTests(AppFixture app)
{
    // Only the form counts here: a point of 65 bytes and 16 bytes beside it.
    private static readonly string DevicePoint = WebEncoders.Base64UrlEncode([0x04, .. RandomNumberGenerator.GetBytes(64)]);
    private static readonly string DeviceSalt = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16));

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private static DateTimeOffset Berlin(DateOnly day, int hour, int minute)
    {
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin").GetUtcOffset(local)).ToUniversalTime();
    }

    private static async Task<string> Get(HttpClient client, string path)
    {
        var html = await client.GetStringAsync(new Uri(path, UriKind.Relative));
        return html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];
    }

    /// <summary>Opens a page and sends one of its forms, like a person without scripts.</summary>
    private static async Task<HttpResponseMessage> Send(HttpClient client, string page, string action, params (string, string)[] fields)
    {
        var opened = await client.GetAsync(new Uri(page, UriKind.Relative));
        var token = TokenPattern().Match(await opened.Content.ReadAsStringAsync()).Groups[1].Value;
        if (opened.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.FirstOrDefault(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)) is { } cookie)
        {
            client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        }

        return await client.PostAsync(new Uri(action, UriKind.Relative), new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))));
    }

    /// <summary>Signs in at this Berlin time with "Ruhig" on, so the session is valid then.</summary>
    private async Task<(Guid UserId, HttpClient Client)> QuietAt(DateTimeOffset now)
    {
        app.Clock.Now = now;
        var person = await app.SignedInAsync();
        await Service<QuietStore>().SetAsync(person.UserId, true);
        return person;
    }

    // 2027-01-04 is a Monday, 2027-01-09 a Saturday, 2026-12-28 the Monday before sport starts.
    [Theory]
    [InlineData("2027-01-04", 8 * 60, false, false, DayPart.Today)]
    [InlineData("2027-01-04", 12 * 60 + 30, false, false, DayPart.Sport)]
    [InlineData("2027-01-04", 12 * 60 + 30, true, false, DayPart.Today)]
    [InlineData("2027-01-04", 14 * 60 + 29, false, false, DayPart.Sport)]
    [InlineData("2027-01-04", 14 * 60 + 30, false, false, DayPart.Today)]
    [InlineData("2027-01-09", 12 * 60 + 30, false, false, DayPart.Today)]
    [InlineData("2026-12-28", 12 * 60 + 30, false, false, DayPart.Today)]
    [InlineData("2027-01-04", 20 * 60 + 30, false, false, DayPart.Evening)]
    [InlineData("2027-01-04", 20 * 60 + 30, false, true, DayPart.Closed)]
    [InlineData("2027-01-04", 18 * 60, false, true, DayPart.Closed)]
    [InlineData("2027-01-04", 11 * 60, false, true, DayPart.Today)]
    [InlineData("2027-01-05", 60, false, false, DayPart.Evening)]
    [InlineData("2027-01-05", 60, false, true, DayPart.Closed)]
    [InlineData("2027-01-05", 4 * 60, false, false, DayPart.Today)]
    public void Only_what_is_due_is_on_the_start_screen(string day, int minute, bool sportDone, bool closed, DayPart expected)
        => Assert.Equal(expected, CoreRules.Now(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture), minute, 12 * 60 + 30, 20 * 60 + 30, sportDone, closed));

    [Fact]
    public void The_hour_plans_the_coming_week_on_Sunday_and_the_running_one_otherwise()
    {
        Assert.Equal(new DateOnly(2027, 1, 11), CoreRules.PlannedWeek(new DateOnly(2027, 1, 10)));
        Assert.Equal(new DateOnly(2027, 1, 4), CoreRules.PlannedWeek(new DateOnly(2027, 1, 9)));
        Assert.Equal(new DateOnly(2027, 1, 4), CoreRules.PlannedWeek(new DateOnly(2027, 1, 4)));
        Assert.Equal(new DateOnly(2027, 1, 3), CoreRules.RoutineDay(new DateOnly(2027, 1, 4), 30));
        var start = Berlin(new DateOnly(2027, 1, 10), 9, 0);
        Assert.Equal(60, CoreRules.MinutesLeft(start, start));
        Assert.Equal(18, CoreRules.MinutesLeft(start, start.AddMinutes(42)));
        Assert.Equal(0, CoreRules.MinutesLeft(start, start.AddHours(5)));
    }

    [Fact]
    public async Task A_fourth_thing_does_not_fit_and_one_done_makes_room()
    {
        var (userId, client) = await app.SignedInAsync();
        var (otherId, _) = await app.SignedInAsync("Zweiter Testmensch");
        var today = Service<TodayRepository>();
        var items = Service<ItemRepository>();
        // Ten at the same moment: exactly three get a place.
        var results = await Task.WhenAll(Enumerable.Range(1, 10).Select(n => today.AddAsync(userId, $"Erfundenes Ding {n}")));
        Assert.Equal(3, results.Count(r => r));
        Assert.True(await today.AddAsync(otherId, "Fremdes Ding"));

        Assert.True(await today.AddSomedayAsync(userId, "Erfundene Idee"));
        var idea = Assert.Single(await Service<SundayRepository>().SomedayAsync(userId));
        Assert.False(await items.PutOnTodayAsync(userId, idea.Id, new DateOnly(2027, 1, 4)));
        Assert.Contains("Auf Heute stehen schon drei Dinge.", await Get(client, $"/item/{idea.Id}?full=True"), StringComparison.Ordinal);

        // The form: "Heute" is refused and keeps the text, "Ponyhof" always works.
        Assert.DoesNotContain("value=\"today\"", await Get(client, "/capture"), StringComparison.Ordinal);
        var refused = await Send(client, "/capture", "/capture", ("text", "Viertes Ding"), ("to", "today"));
        var html = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Leg es auf den Ponyhof.", html, StringComparison.Ordinal);
        Assert.Contains(">Viertes Ding</textarea>", html, StringComparison.Ordinal);
        Assert.Equal("/ponyhof", (await Send(client, "/capture", "/capture", ("text", "Viertes Ding"), ("to", "someday"))).Headers.Location?.ToString());
        Assert.Equal(2, (await Service<SundayRepository>().SomedayAsync(userId)).Count);
        Assert.Contains("Viertes Ding", await Get(client, "/ponyhof"), StringComparison.Ordinal);

        Assert.True(await today.MarkDoneAsync(userId, (await today.OpenAsync(userId))[0].Id));
        Assert.True(await items.PutOnTodayAsync(userId, idea.Id, new DateOnly(2027, 1, 4)));
        Assert.Equal(3, (await today.OpenAsync(userId)).Count);
    }

    [Fact]
    public async Task With_three_things_one_gives_way()
    {
        var start = app.Clock.Now;
        try
        {
            var (userId, client) = await QuietAt(Berlin(new DateOnly(2027, 1, 4), 9, 0));
            var today = Service<TodayRepository>();
            foreach (var n in Enumerable.Range(1, 3))
            {
                Assert.True(await today.AddAsync(userId, $"Erfundenes Ding {n}"));
            }

            var asked = await Send(client, "/capture", "/capture", ("text", "Neues Ding"), ("to", "today"));
            Assert.Contains("Was weicht?", await asked.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var first = (await today.OpenAsync(userId))[0];
            await Send(client, "/capture", "/capture?handler=Swap", ("text", "Neues Ding"), ("id", first.Id.ToString()));
            Assert.Equal(["Erfundenes Ding 2", "Erfundenes Ding 3", "Neues Ding"], (await today.OpenAsync(userId)).Select(i => i.Text));
            var list = await Get(client, "/ponyhof");
            Assert.Contains("Erfundenes Ding 1", list, StringComparison.Ordinal);

            // A tap on the list opens the thing, with few choices.
            Assert.Contains($"href=\"/item/{first.Id}\"", list, StringComparison.Ordinal);
            var parked = await Get(client, $"/item/{first.Id}");
            Assert.Contains("Auf Heute", parked, StringComparison.Ordinal);
            Assert.DoesNotContain("Fokus starten", parked, StringComparison.Ordinal);
            Assert.DoesNotContain("Neu einordnen", parked, StringComparison.Ordinal);

            await Send(client, "/capture", "/capture?handler=Swap", ("text", "Noch eins"), ("id", Guid.Empty.ToString()));
            Assert.Equal(3, (await today.OpenAsync(userId)).Count);
            Assert.Contains("Noch eins", await Get(client, "/ponyhof"), StringComparison.Ordinal);

            // Someone else's thing cannot be moved away.
            var (otherId, other) = await QuietAt(app.Clock.Now);
            await Send(other, "/capture", "/capture?handler=Swap", ("text", "Fremd"), ("id", (await today.OpenAsync(userId))[0].Id.ToString()));
            Assert.Equal(3, (await today.OpenAsync(userId)).Count);
            Assert.Equal("Fremd", Assert.Single(await today.OpenAsync(otherId)).Text);
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(359, true)]
    [InlineData(360, false)]
    [InlineData(1079, false)]
    [InlineData(1080, true)]
    public void Red_from_six_in_the_evening_to_six_in_the_morning(int minute, bool night)
        => Assert.Equal(night, Life.Web.Pages.Look.Night(minute));

    [Fact]
    public async Task Sport_shows_at_noon_and_is_ticked_once()
    {
        var start = app.Clock.Now;
        try
        {
            var (userId, client) = await QuietAt(Berlin(new DateOnly(2027, 1, 4), 12, 45));
            Assert.Contains("href=\"/sport\"", await Get(client, "/"), StringComparison.Ordinal);
            Assert.DoesNotContain("Ding 1 von 3", await Get(client, "/"), StringComparison.Ordinal);
            var things = await Get(client, "/?show=things");
            Assert.Contains("Ding 1 von 3", things, StringComparison.Ordinal);
            // The switch leads back to what the hour calls for.
            Assert.Contains("aria-label=\"Ansicht\"", things, StringComparison.Ordinal);

            var started = await Send(client, "/sport", "/sport?handler=Start");
            var running = started.Headers.Location!.ToString();
            app.Clock.Now = app.Clock.Now.AddSeconds(95);
            // The well counts down: 20 minutes less the 95 seconds.
            Assert.Contains("18:25", await Get(client, running), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Redirect, (await Send(client, running, "/sport?handler=Done")).StatusCode);
            await Service<CoreRepository>().LogSportAsync(userId);
            Assert.Contains("Ding 1 von 3", await Get(client, "/"), StringComparison.Ordinal);
            Assert.Contains("Erledigt.", await Get(client, "/sport"), StringComparison.Ordinal);

            Assert.Equal(1, await Service<CoreRepository>().UndoSportAsync(userId));

            // The kind travels with the start and is kept; anything unknown counts as strength.
            var chosen = await Get(client, "/sport?art=zone2");
            Assert.Contains("Dehnen", chosen, StringComparison.Ordinal);
            await Send(client, "/sport?art=zone2", "/sport?handler=Done", ("art", "zone2"));
            var week = await Service<Life.Web.Body.BodyRepository>().WeekAsync(userId);
            Assert.Equal((20, 0), (week.Zone2Minutes, week.Strength));
            Assert.Equal("strength", CoreRules.SportKind("unfug"));

            // Ten minutes of rest from the same page, and back to it.
            var rest = await Get(client, "/sport?mode=ruhe&art=breath");
            Assert.Contains("data-kind=\"breath\"", rest, StringComparison.Ordinal);
            var logged = await Send(client, "/sport?mode=ruhe", "/rest?handler=Add", ("kind", "nsdr"), ("minutes", "10"), ("from", "sport"));
            Assert.StartsWith("/sport?", logged.Headers.Location?.ToString(), StringComparison.Ordinal);
            Assert.Contains("Fertig.", await Get(client, logged.Headers.Location!.ToString()), StringComparison.Ordinal);
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task The_evening_asks_one_question_rests_and_closes_the_day()
    {
        var start = app.Clock.Now;
        try
        {
            var (userId, client) = await QuietAt(Berlin(new DateOnly(2027, 1, 4), 20, 45));
            var (otherId, _) = await app.SignedInAsync("Zweiter Testmensch");
            Assert.Contains("href=\"/routine\"", await Get(client, "/"), StringComparison.Ordinal);
            Assert.Contains("Was hab ich heute gemacht, nicht geplant?", await Get(client, "/routine"), StringComparison.Ordinal);

            Assert.Equal(HttpStatusCode.BadRequest, (await Send(client, "/routine", "/routine?handler=Save", ("made", "  "))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Send(client, "/routine", "/routine?handler=Save", ("made", "Erfundenes geschafft"))).StatusCode);
            Assert.False((await Service<CoreRepository>().FactsAsync(userId)).Closed);
            Assert.Contains("Erfundenes geschafft", await Get(client, "/routine"), StringComparison.Ordinal);

            // After midnight it still counts for the evening before.
            app.Clock.Now = Berlin(new DateOnly(2027, 1, 5), 0, 20);
            Assert.Equal(HttpStatusCode.Redirect, (await Send(client, "/routine", "/routine?handler=Rested", ("kind", "nsdr"), ("seconds", "600"), ("made", "Erfundenes geschafft"))).StatusCode);
            Assert.True((await Service<CoreRepository>().FactsAsync(userId)).Closed);
            Assert.False((await Service<CoreRepository>().FactsAsync(otherId)).Closed);
            Assert.Contains("Der Tag ist zu.", await Get(client, "/"), StringComparison.Ordinal);
            Assert.Matches("value=\"nsdr\"[^>]*checked", await Get(client, "/routine"));

            // The long evening questions replace their own answers only.
            app.Clock.Now = Berlin(new DateOnly(2027, 1, 4), 23, 0);
            Assert.True(await Service<Life.Web.Checkins.CheckinRepository>().SaveAsync(userId, "evening", new Dictionary<string, IReadOnlyList<string>> { ["day"] = ["4"] }));
            Assert.Equal("Erfundenes geschafft", await Service<CoreRepository>().ReflectionAsync(userId));
            Assert.True((await Service<CoreRepository>().FactsAsync(userId)).Closed);

            // The new day starts open.
            app.Clock.Now = Berlin(new DateOnly(2027, 1, 5), 7, 0);
            Assert.Contains("Ding 1 von 3", await Get(client, "/"), StringComparison.Ordinal);
            Assert.DoesNotContain(app.Claude.Prompts, p => p.Contains("Erfundenes geschafft", StringComparison.Ordinal));
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task The_hour_on_Sunday_leads_through_five_steps()
    {
        var start = app.Clock.Now;
        try
        {
            var (userId, client) = await QuietAt(Berlin(new DateOnly(2027, 1, 10), 9, 0));
            var today = Service<TodayRepository>();
            var sunday = Service<SundayRepository>();
            var monday = new DateOnly(2027, 1, 11);
            Assert.True(await today.AddSomedayAsync(userId, "Erfundener Wunsch"));
            Assert.True(await today.AddSomedayAsync(userId, "Erfundener Unsinn"));
            Assert.Contains("Sonntagsstunde", await Get(client, "/"), StringComparison.Ordinal);

            Task<HttpResponseMessage> Post(string handler, params (string, string)[] fields) => Send(client, "/sunday", "/sunday?handler=" + handler, fields);
            await Post("Start");
            app.Clock.Now = app.Clock.Now.AddMinutes(5);
            Assert.Contains("Schritt 1 von 5 · noch 55 Min.", await Get(client, "/sunday"), StringComparison.Ordinal);
            await Post("Next", ("from", "1"));
            await Post("Next", ("from", "1")); // sent twice
            Assert.Contains("Was ist zu kurz gekommen?", await Get(client, "/sunday"), StringComparison.Ordinal);
            await Post("Neglected", ("area", "nonsense"), ("from", "2"));
            Assert.Equal(2, (await sunday.HourAsync(userId, monday))!.Step);
            await Post("Neglected", ("area", "body"), ("from", "2"));
            Assert.Contains("aus dem Bereich Körper", await Get(client, "/sunday"), StringComparison.Ordinal);

            await Post("Add", ("text", "Erfundenes Wochending 1"));
            await Post("Add", ("text", "Erfundenes Wochending 2"));
            await Post("Next", ("from", "3"));
            var list = await sunday.SomedayAsync(userId);
            Assert.Equal(2, list.Count);
            await Post("In", ("id", list.Single(i => i.Text == "Erfundener Wunsch").Id.ToString()));
            await Post("Strike", ("id", list.Single(i => i.Text == "Erfundener Unsinn").Id.ToString()));
            Assert.Empty(await sunday.SomedayAsync(userId));
            Assert.Equal(3, (await sunday.ThingsAsync(userId, monday)).Count);
            Assert.False(await today.AddToWeekAsync(userId, "Viertes Wochending", monday));

            await Post("Next", ("from", "4"));
            Assert.Equal("/", (await Post("Next", ("from", "5"))).Headers.Location?.ToString());
            Assert.NotNull((await sunday.HourAsync(userId, monday))!.FinishedAt);
            Assert.DoesNotContain("Sonntagsstunde", await Get(client, "/"), StringComparison.Ordinal);

            // On Monday the week's things wait on the capture screen, Today shows only its three places; a week later an open one is back on the list.
            app.Clock.Now = Berlin(monday, 7, 0);
            Assert.Contains("Auf Heute: Erfundenes Wochending 1", await Get(client, "/capture"), StringComparison.Ordinal);
            var first = (await sunday.ThingsAsync(userId, monday))[0];
            await Send(client, "/capture", "/?handler=Take", ("id", first.Id.ToString()));
            Assert.Equal(first.Id, Assert.Single(await today.OpenAsync(userId)).Id);
            Assert.True(await today.MarkDoneAsync(userId, first.Id));
            app.Clock.Now = Berlin(monday.AddDays(6), 9, 0);
            var look = await sunday.LookAsync(userId, monday);
            Assert.Equal((0, 0), (look.SportDays, look.Evenings));
            Assert.Contains(await sunday.ThingsAsync(userId, monday), t => t.Done);
            app.Clock.Now = Berlin(monday.AddDays(7), 9, 0);
            Assert.Equal(2, (await sunday.SomedayAsync(userId)).Count);
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task Another_person_reaches_neither_things_nor_the_hour()
    {
        var (userId, _) = await app.SignedInAsync();
        var (otherId, _) = await app.SignedInAsync("Zweiter Testmensch");
        var sunday = Service<SundayRepository>();
        var monday = CoreRules.PlannedWeek(Service<Life.Web.Security.BerlinClock>().Today);
        await sunday.StartAsync(userId, monday);
        Assert.True(await Service<TodayRepository>().AddToWeekAsync(userId, "Erfundenes Wochending", monday));
        var thing = Assert.Single(await sunday.ThingsAsync(userId, monday));
        Assert.Null(await sunday.HourAsync(otherId, monday));
        Assert.Empty(await sunday.ThingsAsync(otherId, monday));
        Assert.Equal(0, await sunday.OutOfWeekAsync(otherId, thing.Id));
        Assert.False(await sunday.IntoWeekAsync(otherId, thing.Id, monday.AddDays(7)));
    }

    [Fact]
    public async Task At_most_three_notifications_on_a_core_day()
    {
        var start = app.Clock.Now;
        try
        {
            var day = new DateOnly(2027, 1, 4);
            var (userId, client) = await QuietAt(Berlin(day, 6, 0));
            var push = Service<PushRepository>();
            var endpoint = "https://web.push.apple.com/" + Guid.NewGuid().ToString("N");
            Assert.True(await push.SubscribeAsync(userId, endpoint, DevicePoint, DeviceSalt));
            for (var minute = 6 * 60; minute < 24 * 60; minute += 10)
            {
                app.Clock.Now = Berlin(day, minute / 60, minute % 60);
                await push.TickAsync(userId);
            }

            Assert.Equal(["/", "/sport", "/routine"], app.Push.Sent.Where(s => s.Endpoint == endpoint).Select(s => s.Message.Url));

            // The times are set on one page; an evening before five or a sport after the evening is refused.
            app.Clock.Now = Berlin(day, 9, 0);
            var wrong = await Send(client, "/notifications", "/notifications?handler=Save", ("kinds", "sport"), ("morningAt", "07:00"), ("sportAt", "21:00"), ("eveningAt", "20:00"));
            Assert.Contains("Erst morgens, dann Sport, dann abends.", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            await Send(client, "/notifications", "/notifications?handler=Save", ("kinds", "sport"), ("morningAt", "07:00"), ("sportAt", "12:00"), ("eveningAt", "21:00"));
            Assert.Equal(new PushSettings(false, false, true, true, true, 7 * 60, 21 * 60, true, 12 * 60), await push.SettingsAsync(userId));
        }
        finally
        {
            app.Clock.Now = start;
        }
    }

    [Fact]
    public async Task Quiet_asks_for_no_sort_run()
    {
        var (userId, client) = await app.SignedInAsync();
        await Service<QuietStore>().SetAsync(userId, true);
        await Service<PileSorter>().RequestAsync(userId, SortMode.Day);
        await Service<PileSorter>().RequestAsync(userId, SortMode.Addendum);
        Assert.DoesNotContain("Claude sortiert gerade", await Get(client, "/plan"), StringComparison.Ordinal);
    }
}
