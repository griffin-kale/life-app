using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

[Collection("app")]
public sealed class PileTests(AppFixture app)
{
    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private DateOnly Today => Service<BerlinClock>().Today;

    /// <summary>An invented open item that is already sorted and not on Today.</summary>
    private async Task<Guid> OpenItemAsync(Guid userId, string text, string? pile = null, int? dueInDays = null, bool onToday = false)
    {
        var id = Guid.NewGuid();
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            """
            insert into items (id, user_id, text, status, category, pile, on_today, today_rank, due_on, leverage, effort_minutes)
            values (@Id, @UserId, @Text, 'sorted', 'task', @Pile, @OnToday, case when @OnToday then 1 end, @DueOn, 2, 60)
            """,
            new { Id = id, UserId = userId, Text = text, Pile = onToday ? "now" : pile, OnToday = onToday, DueOn = dueInDays is { } d ? Today.AddDays(d).ToDateTime(TimeOnly.MinValue) : (DateTime?)null }, transaction));
        return id;
    }

    private Task<(string? Pile, bool OnToday, string Status, string? Reason)> StateAsync(Guid userId, Guid id)
        => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<(string? Pile, bool OnToday, string Status, string? Reason)>(
            "select pile, on_today, status, pile_reason from items where id = @Id", new { Id = id }, transaction));

    private static JsonObject Entry(int n, string pile, int rank = 1, string reason = "Grund") => new() { ["n"] = n, ["pile"] = pile, ["rank"] = rank, ["reason"] = reason };

    /// <summary>The run numbers items newest first. This finds an item's number in the prompt by its text.</summary>
    private static int NumberOf(string prompt, string text) => int.Parse(Regex.Match(prompt, @"^(\d+)\. " + Regex.Escape(text), RegexOptions.Multiline).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task The_run_suggests_at_most_three_for_today_and_never_touches_the_persons_own_list()
    {
        var (userId, _) = await app.SignedInAsync("Erika Beispiel");
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, 'Carlotta', 'person', 'manual')", new { UserId = userId }, transaction));
        var mine = await OpenItemAsync(userId, "Meine eigene Aufgabe", onToday: true);
        var ids = new List<Guid>();
        foreach (var text in new[] { "Alpha erledigen", "Beta erledigen", "Gamma erledigen", "Delta erledigen", "Carlotta zurückrufen" })
        {
            ids.Add(await OpenItemAsync(userId, text, dueInDays: text.StartsWith("Alpha", StringComparison.Ordinal) ? 1 : null));
        }

        var seen = "";
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            var list = new JsonArray();
            // Claude wants five for today, tries to push the person's own item away, and adds nonsense.
            foreach (var (text, rank) in new[] { ("Alpha erledigen", 1), ("Beta erledigen", 2), ("Gamma erledigen", 3), ("Delta erledigen", 4), ("[Person 1] zurückrufen", 5) })
            {
                list.Add(Entry(NumberOf(prompt, text), "now", rank, "wirkt direkt"));
            }

            list.Add(Entry(NumberOf(prompt, "Meine eigene Aufgabe"), "drop", 1, "veraltet"));
            list.Add(Entry(999, "now"));
            list.Add(Entry(0, "anywhere; drop table items"));
            return new JsonObject { ["list"] = list };
        };

        await Service<PileSorter>().RunAsync(userId, SortMode.Day);

        // Nothing personal and no date leaves the server; deadlines are relative.
        Assert.DoesNotContain("Carlotta", seen, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b20\d\d\b", seen);
        Assert.Contains("Frist: morgen", seen, StringComparison.Ordinal);
        Assert.Contains("STEHT AUF DER HEUTE-LISTE DES MENSCHEN", seen, StringComparison.Ordinal);

        var states = new List<(string? Pile, bool OnToday, string Status, string? Reason)>();
        foreach (var id in ids)
        {
            states.Add(await StateAsync(userId, id));
        }

        Assert.Equal(["now", "now", "now", "week", "week"], states.Select(s => s.Pile));
        Assert.All(states, s => Assert.False(s.OnToday));
        Assert.Equal("wirkt direkt", states[0].Reason);

        var own = await StateAsync(userId, mine);
        Assert.Equal(("now", true, "sorted"), (own.Pile, own.OnToday, own.Status));
        Assert.Equal([mine], (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Id));
    }

    [Fact]
    public async Task What_the_person_moved_today_stays_and_duplicates_merge_only_what_is_free()
    {
        var (userId, _) = await app.SignedInAsync();
        var parkedByHand = await OpenItemAsync(userId, "Von Hand geparkt", pile: "week");
        var keep = await OpenItemAsync(userId, "Steuer machen", pile: "week");
        var duplicate = await OpenItemAsync(userId, "Steuererklärung erledigen", pile: "week");
        var mine = await OpenItemAsync(userId, "Steuer heute", onToday: true);
        Assert.True(await Service<ItemRepository>().MoveToPileAsync(userId, parkedByHand, "parked", Today));

        var seen = "";
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            int N(string text) => NumberOf(prompt, text);
            return new JsonObject
            {
                ["list"] = new JsonArray(Entry(N("Von Hand geparkt"), "now"), Entry(N("Steuer machen"), "week"), Entry(N("Steuererklärung erledigen"), "week"), Entry(N("Steuer heute"), "week")),
                ["duplicates"] = new JsonArray(new JsonObject { ["keep"] = N("Steuer machen"), ["drop"] = new JsonArray(N("Steuererklärung erledigen"), N("Steuer heute"), N("Von Hand geparkt"), N("Steuer machen"), 999) }),
            };
        };

        await Service<PileSorter>().RunAsync(userId, SortMode.Addendum);

        Assert.Contains("HEUTE VOM MENSCHEN GESETZT: parked", seen, StringComparison.Ordinal);
        Assert.Contains("„Von Hand geparkt“ geparkt (war: week)", seen, StringComparison.Ordinal);
        Assert.Contains("5. Nachtrag", seen, StringComparison.Ordinal);
        Assert.Equal("parked", (await StateAsync(userId, parkedByHand)).Pile);
        Assert.Equal("sorted", (await StateAsync(userId, keep)).Status);
        Assert.Equal("archived", (await StateAsync(userId, duplicate)).Status);
        Assert.Equal(keep, await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<Guid>("select merged_into from items where id = @Id", new { Id = duplicate }, transaction)));
        Assert.True((await StateAsync(userId, mine)).OnToday);
        Assert.Equal("sorted", (await StateAsync(userId, mine)).Status);
    }

    [Fact]
    public async Task Taking_a_move_back_within_two_minutes_removes_the_correction()
    {
        var (userId, _) = await app.SignedInAsync();
        var id = await OpenItemAsync(userId, "Hin und her", pile: "week");
        var items = Service<ItemRepository>();
        Task<int> CountAsync() => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<int>("select count(*) from corrections where item_id = @Id", new { Id = id }, transaction));

        Assert.True(await items.MoveToPileAsync(userId, id, "parked", Today));
        Assert.Equal(1, await CountAsync());
        Assert.True(await items.MoveToPileAsync(userId, id, "week", Today));
        Assert.Equal(0, await CountAsync());
        Assert.False(await items.MoveToPileAsync(userId, id, "week", Today));
        Assert.False(await items.MoveToPileAsync(userId, id, "anywhere", Today));

        Assert.True(await items.PutOnTodayAsync(userId, id, Today));
        Assert.Contains(id, (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Id));
        Assert.True(await items.ArchiveAsync(userId, id));
        Assert.DoesNotContain(id, (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Id));
    }

    [Fact]
    public async Task The_first_look_of_the_day_asks_for_one_run_and_a_failed_run_leaves_our_own_sentence()
    {
        var (userId, client) = await app.SignedInAsync();
        await OpenItemAsync(userId, "Etwas Offenes", pile: "week");
        var piles = Service<PileSorter>();
        var calls = 0;
        app.Claude.Answer = _ =>
        {
            calls++;
            throw new HttpRequestException("internal detail 529");
        };

        await client.GetStringAsync("/");
        Assert.Contains(userId, await piles.WaitingAsync());
        await piles.RunRequestedAsync(userId);
        Assert.DoesNotContain(userId, await piles.WaitingAsync());

        // A second look on the same day asks for nothing.
        await client.GetStringAsync("/");
        Assert.DoesNotContain(userId, await piles.WaitingAsync());
        await piles.RunRequestedAsync(userId);
        Assert.Equal(1, calls);

        var plan = await client.GetStringAsync("/plan");
        Assert.Contains("Sortieren hat nicht geklappt. Versuch es später noch einmal.", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("529", plan, StringComparison.Ordinal);
        Assert.Contains("Etwas Offenes", plan, StringComparison.Ordinal);
        Assert.Contains("Diese Woche", plan, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sorter_context_sees_who_waits_but_no_other_run_and_another_person_sees_no_plan()
    {
        var (userId, _) = await app.SignedInAsync();
        var (otherId, other) = await app.SignedInAsync("Andere Person");
        await OpenItemAsync(userId, "Nur mein Plan", pile: "week");
        await Service<PileSorter>().RequestAsync(userId, SortMode.Addendum);
        await Service<PileSorter>().RequestAsync(otherId, SortMode.Addendum);
        await Service<PileSorter>().RunRequestedAsync(otherId);

        var visible = await Service<Database>().InContextAsync([(DbContextKey.Worker, "sorter")], async (connection, transaction) =>
            (await connection.QueryAsync<Guid>("select user_id from sort_runs", transaction: transaction)).AsList());
        Assert.Contains(userId, visible);
        Assert.DoesNotContain(otherId, visible);
        Assert.Equal(0, await Service<Database>().InContextAsync([(DbContextKey.Worker, "sorter")], (connection, transaction) =>
            connection.ExecuteScalarAsync<int>("select count(*) from corrections", transaction: transaction)));

        Assert.DoesNotContain("Nur mein Plan", await other.GetStringAsync("/plan"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await app.CreateClient().GetAsync("/plan")).StatusCode);
    }
}
