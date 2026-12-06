using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Bearings;
using Life.Web.Data;
using Life.Web.Money;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>Money with invented amounts and names only.</summary>
[Collection("app")]
public sealed partial class MoneyTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private MoneyRepository Money => Service<MoneyRepository>();

    private DateOnly Today => Service<BerlinClock>().Today;

    [Fact]
    public void Rules_read_amounts_and_judge_pots()
    {
        Assert.Equal((1250, "Bäcker"), MoneyRules.ParseAmount("12,50 Bäcker"));
        Assert.Equal((1250, "Bäcker"), MoneyRules.ParseAmount("Bäcker 12.50 €"));
        Assert.Equal((6000, "Tanken"), MoneyRules.ParseAmount("Tanken 60"));
        Assert.Equal((399, "Milch"), MoneyRules.ParseAmount("3,99€ Milch"));
        Assert.Equal((350, "2 Brötchen"), MoneyRules.ParseAmount("2 Brötchen 3,50"));
        Assert.Equal((1500, "Kino"), MoneyRules.ParseAmount("15 Euro für Kino"));
        Assert.Null(MoneyRules.ParseAmount("Bäcker"));
        Assert.Null(MoneyRules.ParseAmount("0 € Probe"));

        long[] cents = [1250, 120000, 0];
        Assert.Equal(["12,50 €", "1.200 €", "0 €"], cents.Select(MoneyRules.Euro));
        string[] typed = ["150", "12,50", "1.200", "1.200,50", "12.5"];
        Assert.Equal([15000L, 1250, 120000, 120050, 1250], typed.Select(t => MoneyRules.Cents(t)!.Value));
        string[] wrong = ["abc", "-5", "0", "", "12,345", "200000"];
        Assert.All(wrong, t => Assert.Null(MoneyRules.Cents(t)));

        Assert.Equal(new PotState(18000, 13000, "noch 130 €", false), MoneyRules.State(15000, 5000, 3000, 0));
        Assert.Equal(30000, MoneyRules.State(15000, 0, 90000, 0).Frame);
        Assert.Equal(new PotState(15000, -2000, "20 € drüber", true), MoneyRules.State(15000, 17000, 0, 2));
        Assert.Equal("noch etwa 80–130 €", MoneyRules.State(15000, 5000, 0, 4).Display);
        Assert.Equal("fast leer", MoneyRules.State(15000, 14000, 0, 6).Display);

        var monday = new DateOnly(2026, 12, 7);
        Assert.Equal(200, MoneyRules.Allowance(200, monday, monday, 0));
        Assert.Equal(0, MoneyRules.Allowance(200, monday.AddDays(2), monday.AddDays(6), 0));
        Assert.Equal(150, MoneyRules.Allowance(200, monday.AddDays(2), monday.AddDays(7), 50));
        Assert.Equal(0, MoneyRules.Allowance(200, monday.AddDays(3), monday, 0));

        var profile = new MoneyProfile(400000, 200000, 50000, [("Fernseher", 90000), ("Handy", 30000)], 450000, 70000, 12);
        Assert.Equal(416667, MoneyRules.Monthly(profile));
        var steps = MoneyRules.Steps(profile);
        Assert.Equal([true, false, true, false, false, true, false], steps.Select(s => s.Done));
        Assert.Equal(2, MoneyRules.Current(steps).Number);
        Assert.Contains("Handy", steps[3].Explanation, StringComparison.Ordinal);

        string[] pots = ["Alltag", "Familie"];
        Assert.Equal("Familie", MoneyRules.CheckPot(new JsonObject { ["pot"] = " familie " }, pots));
        Assert.Null(MoneyRules.CheckPot(new JsonObject { ["pot"] = "Urlaub" }, pots));
        Assert.Null(MoneyRules.CheckPot(new JsonObject { ["pot"] = 3 }, pots));
    }

    [Fact]
    public async Task Spendings_find_their_pot_without_an_amount_going_to_Claude()
    {
        var (userId, _) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync();
        Assert.Equal("Gib dem Topf einen Namen.", await Money.AddPotAsync(userId, "week", " ", "150", null));
        Assert.Equal("Trag einen Betrag ein, zum Beispiel 150 oder 12,50.", await Money.AddPotAsync(userId, "week", "Alltag", "viel", null));
        Assert.Null(await Money.AddPotAsync(userId, "week", "Alltag", "150", null));

        // One weekly pot: no question to Claude.
        var before = app.Claude.Prompts.Count;
        Assert.Null(await Money.SpendAsync(userId, "12,50 Bäcker", null));
        Assert.Equal(before, app.Claude.Prompts.Count);

        Assert.Null(await Money.AddPotAsync(userId, "week", "Familie", "100", null));
        Assert.Null(await Money.AddPotAsync(userId, "child", "Tilda Beispiel", "2", null));
        app.Claude.Answer = prompt => prompt.StartsWith("GELD", StringComparison.Ordinal) ? new JsonObject { ["pot"] = "Familie" } : [];
        Assert.Null(await Money.SpendAsync(userId, "Zoo 37,80", null));
        var prompt = app.Claude.Prompts[^1];
        Assert.Contains("Ausgabe: Zoo", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("37", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Tilda", prompt, StringComparison.Ordinal);

        app.Claude.Answer = _ => new JsonObject { ["pot"] = "Ausgedacht" };
        Assert.Null(await Money.SpendAsync(userId, "Kiosk 4", null));
        var overview = await Money.OverviewAsync(userId);
        var child = overview.Children.Single();
        Assert.Null(await Money.SpendAsync(userId, "Eis 1,50", child.Pot.Id));
        Assert.Equal("Diesen Topf gibt es nicht.", await Money.SpendAsync(stranger, "Eis 1", child.Pot.Id));
        Assert.Equal("Schreib einen Betrag dazu, zum Beispiel „12,50 Bäcker“.", await Money.SpendAsync(userId, "Eis", null));

        overview = await Money.OverviewAsync(userId);
        Assert.Equal((1250L + 400, 3780L), (overview.Week.Single(w => w.Pot.Name == "Alltag").Spent, overview.Week.Single(w => w.Pot.Name == "Familie").Spent));
        // Pocket money comes on Mondays; started today it is there at once only when today is a Monday.
        Assert.Equal((MoneyRules.Weekday(Today) == 0 ? 200 : 0) - 150, overview.Children.Single().Credit);
        Assert.Equal(4, overview.Bookings.Count);
        Assert.Empty((await Money.OverviewAsync(stranger)).Bookings);

        var kiosk = overview.Bookings.Single(b => b.Text == "Kiosk");
        Assert.Equal(0, await Money.DeleteBookingAsync(stranger, kiosk.Id));
        Assert.Equal(1, await Money.DeleteBookingAsync(userId, kiosk.Id));
        Assert.Equal(3, (await Money.OverviewAsync(userId)).Bookings.Count);
    }

    [Fact]
    public async Task Leftovers_carry_one_week_and_the_ring_counts_pots_within_their_frame()
    {
        var (userId, _) = await app.SignedInAsync();
        var monday = MoneyRules.Monday(Today);
        await Service<Database>().AsUserAsync(userId, async (connection, transaction) =>
        {
            var alltag = await connection.ExecuteScalarAsync<Guid>(
                "insert into money_pots (user_id, name, kind, amount_cents, starts_on) values (@UserId, 'Alltag', 'week', 10000, @Start) returning id",
                new { UserId = userId, Start = monday.AddDays(-14).ToDateTime(TimeOnly.MinValue) }, transaction);
            var spass = await connection.ExecuteScalarAsync<Guid>(
                "insert into money_pots (user_id, name, kind, amount_cents, starts_on) values (@UserId, 'Spaß', 'week', 5000, @Start) returning id",
                new { UserId = userId, Start = monday.AddDays(-14).ToDateTime(TimeOnly.MinValue) }, transaction);
            async Task Book(Guid pot, DateOnly day, int cents) => await connection.ExecuteAsync(
                "insert into money_bookings (user_id, day, cents, text, pot_id) values (@UserId, @Day, @Cents, 'Erfunden', @Pot)",
                new { UserId = userId, Day = day.ToDateTime(TimeOnly.MinValue), Cents = cents, Pot = pot }, transaction);
            await Book(alltag, monday.AddDays(-12), 12000);
            await Book(alltag, monday.AddDays(-5), 6000);
            await Book(alltag, monday, 13000);
            await Book(spass, monday.AddDays(-6), 1000);
            await Book(spass, monday, 6000);
            return 0;
        });

        var week = (await Money.OverviewAsync(userId)).Week;
        // Alltag: 40 € left last week, frame 140 €, 130 € spent. Spaß: frame capped at twice 50 €.
        Assert.Equal((4000L, 14000L, false), (week[0].Carry, week[0].State.Frame, week[0].State.Over));
        Assert.Equal((4000L, 9000L), (week[1].Carry, week[1].State.Frame));
        Assert.Empty((await Money.OverviewAsync(userId)).Warnings);

        var rings = await Service<RingRepository>().WeeksAsync(userId);
        Assert.Equal((2.0, 2.0), Pots(rings, monday));
        Assert.Equal((1.0, 2.0), Pots(rings, monday.AddDays(-14)));
        Assert.Equal((2.0, 2.0), Pots(rings, monday.AddDays(-7)));
        Assert.DoesNotContain(rings.Single(r => r.Monday == monday.AddDays(-21)).Parts["money"], p => p.Name == "Töpfe im Rahmen");

        static (double, double) Pots(IReadOnlyList<WeekRings> rings, DateOnly monday)
        {
            var found = rings.Single(r => r.Monday == monday).Parts["money"].Single(p => p.Name == "Töpfe im Rahmen");
            return (found.Actual, found.Goal);
        }
    }

    [Fact]
    public async Task The_money_pages_work_as_plain_forms()
    {
        var (_, client) = await app.SignedInAsync();
        Assert.Contains("href=\"/money\"", await client.GetStringAsync(new Uri("/leben", UriKind.Relative)), StringComparison.Ordinal);
        var page = await client.GetAsync(new Uri("/money/pots", UriKind.Relative));
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string path, params (string Key, string Value)[] fields)
            => client.PostAsync(new Uri(path, UriKind.Relative), new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));

        Assert.Contains("Trag einen Betrag ein", await (await PostAsync("/money/pots?handler=Add", ("kind", "week"), ("name", "Alltag"), ("amount", "x"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("/money/pots?handler=Add", ("kind", "week"), ("name", "Alltag"), ("amount", "150"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("/money/pots?handler=Add", ("kind", "savings"), ("name", "Urlaub"), ("amount", "2.000"), ("balance", "500"))).StatusCode);
        var pots = await client.GetStringAsync(new Uri("/money/pots", UriKind.Relative));
        Assert.Contains("500 € da (25 %)", pots, StringComparison.Ordinal);
        Assert.DoesNotContain("style=", pots, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("/money?handler=Spend", ("text", "12,50 Bäcker"))).StatusCode);
        var money = await client.GetStringAsync(new Uri("/money", UriKind.Relative));
        Assert.Contains("Bäcker · 12,50 €", money, StringComparison.Ordinal);
        Assert.Contains("Rahmen 150 €", money, StringComparison.Ordinal);
        Assert.Contains("Schreib einen Betrag dazu", await (await PostAsync("/money?handler=Spend", ("text", "Bäcker"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("/money/plan?handler=Item", ("kind", "income"), ("name", "Gehalt"), ("amount", "4.000"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("/money/plan?handler=Profile", ("reserve", "10.000"), ("rate", ""), ("months", "6"))).StatusCode);
        Assert.Contains("Trag Beträge", await (await PostAsync("/money/plan?handler=Profile", ("reserve", "viel"), ("rate", ""), ("months", "6"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var plan = await client.GetStringAsync(new Uri("/money/plan", UriKind.Relative));
        Assert.Contains("Gehalt · 4.000 €", plan, StringComparison.Ordinal);
        Assert.Contains("value=\"10.000\"", plan, StringComparison.Ordinal);
        Assert.Contains("value=\"6\" checked", plan, StringComparison.Ordinal);
    }
}
