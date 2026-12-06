using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Bearings;
using Life.Web.Claude;
using Life.Web.Data;
using Life.Web.People;
using Life.Web.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>People and contacts. Every name here is invented.</summary>
[Collection("app")]
public sealed partial class PeopleTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>() where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private PeopleRepository People => Service<PeopleRepository>();

    private DateOnly Today => Service<BerlinClock>().Today;

    [Fact]
    public void Rules_for_rhythm_birthdays_and_friendship()
    {
        var day = new DateOnly(2026, 12, 7);
        Assert.Equal((6, false), PeopleRules.Due(day.AddDays(-6), day.AddDays(-30), 7, day));
        Assert.Equal((7, true), PeopleRules.Due(null, day.AddDays(-7), 7, day));
        Assert.Equal(0, PeopleRules.UntilBirthday(new DateOnly(1990, 12, 7), day));
        Assert.Equal(364, PeopleRules.UntilBirthday(new DateOnly(1990, 12, 6), day));
        Assert.Equal(83, PeopleRules.UntilBirthday(new DateOnly(1992, 2, 29), day));
        Assert.Equal(84, PeopleRules.UntilBirthday(new DateOnly(1992, 2, 29), new DateOnly(2027, 12, 7)));
        Assert.Equal(("Bekannte", (int?)50), PeopleRules.Friendship(49.9));
        Assert.Equal(("Freund", (int?)200), PeopleRules.Friendship(90));
        Assert.Equal(("enger Freund", (int?)null), PeopleRules.Friendship(200));
        Assert.Equal(["noch kein Kontakt", "heute", "gestern", "vor 9 Tagen"], new[] { PeopleRules.Since(null, 3), PeopleRules.Since(day, 0), PeopleRules.Since(day, 1), PeopleRules.Since(day, 9) });

        string[] names = ["Hannes", "Erika Beispiel", "Ana"];
        Assert.Equal(["Erika Beispiel"], PeopleRules.Mentioned("Kaffee mit erika beispiel morgen", names, n => n));
        Assert.Equal(["Hannes"], PeopleRules.Mentioned("Hannes' Geburtstag und Hannes", names, n => n));
        Assert.Equal(["Ana"], PeopleRules.Mentioned("Anas Buch zurückgeben", names, n => n));
        Assert.Empty(PeopleRules.Mentioned("Johannes und Banane", names, n => n));
    }

    [Fact]
    public async Task People_are_masked_counted_from_entries_and_stay_with_the_person()
    {
        var (userId, _) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync();
        Assert.Equal("Schreib einen Namen mit mindestens zwei Buchstaben.", await People.AddAsync(userId, " E ", "friends"));
        Assert.Equal("Wähl einen Kreis.", await People.AddAsync(userId, "Erika Beispiel", "enemies"));
        Assert.Null(await People.AddAsync(userId, "Erika Beispiel", "friends"));
        Assert.Equal("erika beispiel steht schon in deiner Liste.", await People.AddAsync(userId, "erika beispiel", "family"));
        Assert.Null(await People.AddAsync(userId, "Max Mustermann", "family"));

        // From now on the name reaches Claude only as a placeholder.
        app.Claude.Answer = _ => [];
        await Service<ClaudeClient>().AskJsonAsync(userId, "Treffen mit Erika Beispiel planen");
        Assert.DoesNotContain("Erika", app.Claude.Prompts[^1], StringComparison.Ordinal);

        // A mention in a new entry is a contact, once per entry.
        Assert.True(await Service<TodayRepository>().AddAsync(userId, "Kaffee mit Erika Beispiel und Max Mustermann"));
        Assert.True(await Service<TodayRepository>().AddAsync(stranger, "Erika Beispiel anrufen"));
        var overview = await People.OverviewAsync(userId);
        var erika = overview.All.Single(p => p.Person.Name == "Erika Beispiel");
        Assert.Equal((Today, 1, 0), (erika.Person.Last, erika.Person.Count, erika.Since));

        Assert.True(await People.ContactAsync(userId, erika.Person.Id, "meet3"));
        Assert.True(await People.ContactAsync(userId, erika.Person.Id, "message"));
        Assert.False(await People.ContactAsync(userId, erika.Person.Id, "letter"));
        Assert.False(await People.ContactAsync(stranger, erika.Person.Id, "call"));
        overview = await People.OverviewAsync(userId);
        Assert.Equal((180, 3, 3.0), (overview.WeekMinutes, overview.All.Single(p => p.Person.Name == "Erika Beispiel").Person.Count, overview.All.Single(p => p.Person.Name == "Erika Beispiel").Hours));
        Assert.Equal(("Bekannte", (int?)50), overview.All.Single(p => p.Person.Name == "Erika Beispiel").Friendship);
        Assert.Empty((await People.OverviewAsync(stranger)).All);

        var max = overview.All.Single(p => p.Person.Name == "Max Mustermann").Person.Id;
        Assert.Equal(1, await People.SetBirthdayAsync(userId, max, Today.AddYears(-30).AddDays(3)));
        Assert.Equal(0, await People.SetBirthdayAsync(userId, max, Today.AddDays(1)));
        Assert.Equal(1, await People.SetRhythmAsync(userId, max, 30));
        Assert.Equal(0, await People.SetRhythmAsync(userId, max, 8));
        Assert.Equal(0, await People.SetCircleAsync(stranger, max, "team"));
        overview = await People.OverviewAsync(userId);
        Assert.Equal(3, overview.Birthdays.Single().UntilBirthday);
        Assert.Equal(30, overview.All.Single(p => p.Person.Id == max).Person.RhythmDays);

        // Names Claude reported appear as suggestions until the person is in the list.
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into protected_names (user_id, name, kind, origin) values (@UserId, 'Lea Erfunden', 'person', 'learned'), (@UserId, 'Beispiel GmbH', 'company', 'learned')", new { UserId = userId }, transaction));
        Assert.Equal(["Lea Erfunden"], (await People.OverviewAsync(userId)).Suggestions);

        Assert.Equal(1, await People.RemoveAsync(userId, max));
        Assert.Equal(0, await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<int>(
            "select count(*)::int from contacts where person_id = @Id", new { Id = max }, transaction)));
    }

    [Fact]
    public async Task Time_with_people_fills_the_people_ring()
    {
        var (userId, _) = await app.SignedInAsync();
        var rings = await Service<RingRepository>().WeeksAsync(userId);
        Assert.Equal(["Erledigtes für Menschen"], rings[^1].Parts["people"].Select(p => p.Name));
        await People.AddAsync(userId, "Erika Beispiel", "friends");
        var id = (await People.OverviewAsync(userId)).All.Single().Person.Id;
        await People.ContactAsync(userId, id, "meet3");
        await People.ContactAsync(userId, id, "meet1");
        var week = (await Service<RingRepository>().WeeksAsync(userId)).Single(r => r.Monday <= Today && Today < r.Monday.AddDays(7));
        Assert.Equal((4.0, 6.0), (week.Parts["people"][1].Actual, week.Parts["people"][1].Goal));
        Assert.Equal((1.0, 1.0), (week.Parts["people"][2].Actual, week.Parts["people"][2].Goal));
    }

    [Fact]
    public async Task The_people_page_works_as_plain_forms()
    {
        var (_, client) = await app.SignedInAsync();
        Assert.Contains("href=\"/people\"", await client.GetStringAsync(new Uri("/leben", UriKind.Relative)), StringComparison.Ordinal);
        var page = await client.GetAsync(new Uri("/people", UriKind.Relative));
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        Task<HttpResponseMessage> PostAsync(string handler, params (string Key, string Value)[] fields)
            => client.PostAsync(new Uri("/people?handler=" + handler, UriKind.Relative), new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("Add", ("name", "Erika Beispiel"), ("circle", "family"))).StatusCode);
        Assert.Contains("steht schon", await (await PostAsync("Add", ("name", "Erika Beispiel"), ("circle", "family"))).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var html = await client.GetStringAsync(new Uri("/people", UriKind.Relative));
        var id = Regex.Match(html, "id=\"p-([0-9a-f-]{36})\"").Groups[1].Value;
        Assert.Contains("noch kein Kontakt", html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("Contact", ("id", id), ("choice", "call"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("Birthday", ("id", id), ("birthday", "1988-03-14"))).StatusCode);
        html = await client.GetStringAsync(new Uri("/people?open=" + id, UriKind.Relative));
        Assert.Contains("heute · 0,3 Std.", html, StringComparison.Ordinal);
        Assert.Contains("value=\"1988-03-14\"", html, StringComparison.Ordinal);
        Assert.Contains("Diese Woche 0,3 Std. mit Menschen, davon Familie 0,3 Std.", html, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("Remove", ("id", id))).StatusCode);
        Assert.DoesNotContain("Erika", await client.GetStringAsync(new Uri("/people", UriKind.Relative)), StringComparison.Ordinal);
    }
}
