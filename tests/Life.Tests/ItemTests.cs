using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Claude;
using Life.Web.Data;
using Life.Web.Items;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

[Collection("app")]
public sealed partial class ItemTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private async Task<Guid> CaptureAsync(Guid userId, string text)
    {
        Assert.True(await Service<TodayRepository>().AddAsync(userId, text));
        return (await Service<TodayRepository>().OpenAsync(userId))[^1].Id;
    }

    private Task<T> ReadAsync<T>(Guid userId, string sql, object parameters)
        => Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<T>(sql, parameters, transaction));

    private Task<int> ProtectAsync(Guid userId, string name, string kind = "person")
        => Service<Database>().AsUserAsync(userId, (connection, transaction) =>
            connection.ExecuteAsync("insert into protected_names (user_id, name, kind, origin) values (@UserId, @Name, @Kind, 'manual')", new { UserId = userId, Name = name, Kind = kind }, transaction));

    [Fact]
    public async Task Claude_gets_placeholders_and_only_the_weekday_and_the_answer_gets_the_names_back()
    {
        var (userId, _) = await app.SignedInAsync("Erika Beispiel");
        await ProtectAsync(userId, "Erika Beispiel");
        await ProtectAsync(userId, "Carlotta");
        await ProtectAsync(userId, "Musterwerk GmbH", "company");
        var id = await CaptureAsync(userId, "Carlotta wegen dem Musterwerk GmbH-Angebot anrufen, 0170 1234567, bis in drei Tagen");
        string seen = "";
        app.Claude.Answer = prompt =>
        {
            seen = prompt;
            return new JsonObject
            {
                ["type"] = "thought", ["category"] = "task", ["wealth_kind"] = "money", ["title"] = "Angebot klären",
                ["clean_text"] = "[Person 1] wegen des Angebots von [Firma 1] anrufen.", ["next_step"] = "[Person 1] anrufen", ["reason"] = "Frist",
                ["leverage"] = 2, ["effort_minutes"] = 15, ["due_in_days"] = 3,
                ["names"] = new JsonArray(new JsonObject { ["name"] = "Hafenstraße", ["kind"] = "place" }, new JsonObject { ["name"] = "[Person 9]", ["kind"] = "person" }),
            };
        };

        await Service<ItemSorter>().SortAsync(userId, id);

        Assert.DoesNotContain("Carlotta", seen, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Musterwerk", seen, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Erika", seen, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0170", seen, StringComparison.Ordinal);
        Assert.Contains("[Person", seen, StringComparison.Ordinal);
        Assert.Contains("[Firma 1]-Angebot", seen, StringComparison.Ordinal);
        Assert.Contains("[Telefon 1]", seen, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b20\d\d\b", seen);
        Assert.Matches("Heute ist (Montag|Dienstag|Mittwoch|Donnerstag|Freitag|Samstag|Sonntag)\\.", seen);

        var item = (await Service<ItemRepository>().FindAsync(userId, id))!;
        Assert.Equal("sorted", item.Status);
        Assert.Equal((short)2, await ReadAsync<short>(userId, "select leverage from items where id = @Id", new { Id = id }));
        Assert.Equal(15, await ReadAsync<int>(userId, "select effort_minutes from items where id = @Id", new { Id = id }));
        Assert.Equal("Carlotta anrufen", item.NextStep);
        Assert.Equal("Carlotta wegen des Angebots von Musterwerk GmbH anrufen.", item.Text);
        Assert.Equal(Service<Life.Web.Security.BerlinClock>().Today.AddDays(3), DateOnly.FromDateTime(await ReadAsync<DateTime>(userId, "select due_on from items where id = @Id", new { Id = id })));
        Assert.Equal(Service<Life.Web.Security.BerlinClock>().Today.AddDays(3), item.DueOn);
        Assert.Equal("Carlotta wegen dem Musterwerk GmbH-Angebot anrufen, 0170 1234567, bis in drei Tagen", await ReadAsync<string>(userId, "select raw_text from items where id = @Id", new { Id = id }));

        // The name Claude found is protected from the next call on. A placeholder is never learned as a name.
        var names = await Service<ClaudeClient>().ProtectedNamesAsync(userId);
        Assert.Contains(names, n => n.Name == "Hafenstraße" && n.Kind == NameKind.Place);
        Assert.DoesNotContain(names, n => n.Name.StartsWith('['));
    }

    [Fact]
    public async Task Claudes_answer_is_checked_against_fixed_lists_and_cut_to_length()
    {
        var (userId, _) = await app.SignedInAsync();
        var id = await CaptureAsync(userId, "Etwas festhalten");
        var onToday = await CaptureAsync(userId, "Bleibt auf Heute");
        Assert.True(await Service<ItemRepository>().TakeOffTodayAsync(userId, id, Service<Life.Web.Security.BerlinClock>().Today));
        app.Claude.Answer = _ => new JsonObject
        {
            ["type"] = "malware", ["category"] = "note; drop table items", ["wealth_kind"] = 7, ["title"] = new string('t', 900),
            ["next_step"] = new string('s', 900), ["leverage"] = 99, ["effort_minutes"] = 17, ["due_in_days"] = -4000, ["names"] = "kein Feld",
        };

        await Service<ItemSorter>().SortAsync(userId, id);
        await Service<ItemSorter>().SortAsync(userId, onToday);

        var row = await ReadAsync<(string Type, string Category, string? WealthKind, int TitleLength, int StepLength, short? Leverage, int? Effort, DateTime? DueOn)>(userId,
            "select type, category, wealth_kind, char_length(title), char_length(next_step), leverage, effort_minutes, due_on from items where id = @Id", new { Id = id });
        Assert.Equal("thought", row.Type);
        Assert.Equal("note", row.Category);
        // An unknown category becomes a note, but what stands on Today stays a task.
        Assert.Equal("task", await ReadAsync<string>(userId, "select category from items where id = @Id", new { Id = onToday }));
        Assert.Null(row.WealthKind);
        Assert.Equal(200, row.TitleLength);
        Assert.Equal(300, row.StepLength);
        Assert.Null(row.Leverage);
        Assert.Null(row.Effort);
        Assert.Null(row.DueOn);
    }

    [Fact]
    public async Task The_note_never_goes_to_claude_and_the_own_title_survives_sorting_again()
    {
        var (userId, _) = await app.SignedInAsync();
        var id = await CaptureAsync(userId, "Keller aufräumen");
        var items = Service<ItemRepository>();
        Assert.True(await items.SetTitleAsync(userId, id, "Keller: nur die linke Wand"));
        Assert.True(await items.SetNoteAsync(userId, id, "Geheime Notiz nur für mich"));
        var prompts = new List<string>();
        app.Claude.Answer = prompt =>
        {
            prompts.Add(prompt);
            return new JsonObject { ["category"] = "task", ["title"] = "Keller entrümpeln", ["next_step"] = "Kisten sortieren" };
        };

        await Service<ItemSorter>().SortAsync(userId, id);
        Assert.True(await items.SortAgainAsync(userId, id));
        await Service<ItemSorter>().SortAsync(userId, id);

        Assert.Equal(2, prompts.Count);
        Assert.All(prompts, p => Assert.DoesNotContain("Geheime Notiz", p, StringComparison.Ordinal));
        var item = (await items.FindAsync(userId, id))!;
        Assert.Equal("Keller: nur die linke Wand", item.Title);
        Assert.Equal("Keller: nur die linke Wand", item.Label);
        Assert.Equal("Geheime Notiz nur für mich", item.Note);
    }

    [Fact]
    public async Task A_failed_call_leaves_our_own_sentence_and_the_sorter_gives_up_after_three_attempts()
    {
        var (userId, _) = await app.SignedInAsync();
        var id = await CaptureAsync(userId, "Wird nicht eingeordnet");
        app.Claude.Answer = _ => throw new HttpRequestException("secret-internal-detail api.anthropic.com 529");
        var sorter = Service<ItemSorter>();

        await sorter.SortAsync(userId, id);
        var item = (await Service<ItemRepository>().FindAsync(userId, id))!;
        Assert.Equal("new", item.Status);
        Assert.Equal("Einordnen hat nicht geklappt.", item.SortError);
        Assert.Contains(await sorter.WaitingAsync(), w => w.Id == id);

        await sorter.SortAsync(userId, id);
        await sorter.SortAsync(userId, id);
        Assert.DoesNotContain(await sorter.WaitingAsync(), w => w.Id == id);
        Assert.Contains("Wird nicht eingeordnet", (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Text));

        app.Claude.Answer = _ => throw new ClaudeUnavailableException("Der Claude-Schlüssel gilt nicht mehr.");
        Assert.True(await Service<ItemRepository>().SortAgainAsync(userId, id));
        await sorter.SortAsync(userId, id);
        Assert.Equal("Der Claude-Schlüssel gilt nicht mehr.", (await Service<ItemRepository>().FindAsync(userId, id))!.SortError);
    }

    [Fact]
    public async Task The_sorter_context_sees_only_items_that_wait()
    {
        var (userId, _) = await app.SignedInAsync();
        var waiting = await CaptureAsync(userId, "wartet");
        var sorted = await CaptureAsync(userId, "ist fertig");
        app.Claude.Answer = _ => new JsonObject { ["category"] = "task" };
        await Service<ItemSorter>().SortAsync(userId, sorted);

        var visible = await Service<Database>().InContextAsync([(DbContextKey.Worker, "sorter")], async (connection, transaction) =>
            (await connection.QueryAsync<Guid>("select id from items", transaction: transaction)).AsList());
        Assert.Contains(waiting, visible);
        Assert.DoesNotContain(sorted, visible);

        // Seeing is all the sorter context may do. Changes need the person's own context.
        Assert.Equal(0, await Service<Database>().InContextAsync([(DbContextKey.Worker, "sorter")], (connection, transaction) =>
            connection.ExecuteAsync("update items set text = 'x' where id = @Id", new { Id = waiting }, transaction)));
        Assert.Equal(0, await Service<Database>().InContextAsync([(DbContextKey.Worker, "sorter")], (connection, transaction) =>
            connection.ExecuteAsync("delete from items where id = @Id", new { Id = waiting }, transaction)));
        Assert.Equal("wartet", (await Service<ItemRepository>().FindAsync(userId, waiting))!.Text);
    }

    [Fact]
    public async Task The_item_page_changes_order_and_today_and_is_closed_to_other_people()
    {
        var (userId, client) = await app.SignedInAsync();
        var first = await CaptureAsync(userId, "erstes");
        var second = await CaptureAsync(userId, "zweites");
        var third = await CaptureAsync(userId, "drittes");

        var page = await client.GetAsync($"/item/{third}");
        var html = await page.Content.ReadAsStringAsync();
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(html).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string url, params (string Key, string Value)[] fields)
            => client.PostAsync(url, new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token)).ToDictionary(f => f.Key, f => f.Value)));

        await PostAsync($"/item/{third}?handler=Move", ("by", "-1"));
        await PostAsync($"/item/{third}?handler=Move", ("by", "-1"));
        await PostAsync($"/item/{third}?handler=Move", ("by", "-1"));
        Assert.Equal([third, first, second], (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Id));

        await PostAsync($"/item/{first}?handler=OffToday");
        Assert.Equal([third, second], (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Id));
        await PostAsync($"/item/{first}?handler=OnToday");
        Assert.Equal([third, second, first], (await Service<TodayRepository>().OpenAsync(userId)).Select(i => i.Id));

        await PostAsync($"/item/{second}?handler=Title", ("title", "Zweites, umbenannt"), ("note", "Zeile eins\r\nZeile zwei"));
        var renamed = (await Service<ItemRepository>().FindAsync(userId, second))!;
        Assert.Equal("Zweites, umbenannt", renamed.Label);
        Assert.Equal("Zeile eins\nZeile zwei", renamed.Note);
        Assert.Contains("Zweites, umbenannt", await client.GetStringAsync("/"), StringComparison.Ordinal);

        var (_, stranger) = await app.SignedInAsync("Fremde Person");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/item/{second}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/item/{Guid.NewGuid()}")).StatusCode);
    }
}
