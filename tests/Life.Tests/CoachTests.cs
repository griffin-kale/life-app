using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Life.Web.Checkins;
using Life.Web.Claude;
using Life.Web.Coach;
using Life.Web.Data;
using Life.Web.Money;
using Life.Web.People;
using Life.Web.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace Life.Tests;

/// <summary>
/// The coach: checked actions, warnings and patterns Life computes itself, no raw health values or amounts for Claude,
/// the sentence of the day in the background and the page as plain forms. Invented people and data only.
/// </summary>
[Collection("app")]
public sealed partial class CoachTests(AppFixture app)
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private T Service<T>()
        where T : notnull => app.Factory.Services.GetRequiredService<T>();

    private CoachRepository Coach => Service<CoachRepository>();

    private static readonly IReadOnlyDictionary<string, string> NoAmounts = new Dictionary<string, string>();

    private static ActionContext Context(int notes = 0, IReadOnlyList<(string, string)>? projects = null, IReadOnlyList<string>? savings = null, IReadOnlyDictionary<string, string>? amounts = null)
        => new(notes, projects ?? [], savings ?? [], amounts ?? NoAmounts);

    private static JsonNode Actions(string json) => JsonNode.Parse(json)!;

    [Fact]
    public void Amounts_become_placeholders_and_come_back_only_for_the_person()
    {
        var (masked, amounts) = CoachRules.MaskAmounts("Rücklage 20.000 €, Sparrate 450 Euro, Kaffee 3,50€ und € 300. Termin um 14:30, 3 Kinder, Kapitel 12.");
        Assert.Equal("Rücklage [Betrag 1], Sparrate [Betrag 2], Kaffee [Betrag 3] und [Betrag 4]. Termin um 14:30, 3 Kinder, Kapitel 12.", masked);
        Assert.Equal(["20.000", "450", "3,50", "300"], amounts.Values);
        Assert.Equal("Gut, 450 € im Monat.", CoachRules.RestoreAmounts("Gut, [Betrag 2] im Monat.", amounts));
        Assert.DoesNotContain(masked, c => char.IsDigit(c) && masked.Contains("20.000", StringComparison.Ordinal));
    }

    [Fact]
    public void Actions_are_checked_against_fixed_lists_and_limits()
    {
        // Notes: at most sixty, a short text is no note, forgetting needs a known number.
        Assert.IsType<Remember>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"merken","text":"Wohlfühlrahmen gilt"}]"""), Context())));
        Assert.Empty(CoachRules.CheckActions(Actions("""[{"art":"merken","text":"ok"}]"""), Context()));
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"merken","text":"Noch etwas"}]"""), Context(notes: CoachRules.MaxNotes))));
        var two = CoachRules.CheckActions(Actions("""[{"art":"merken","text":"Eins ist fest"},{"art":"merken","text":"Zwei ist fest"}]"""), Context(notes: CoachRules.MaxNotes - 1));
        Assert.IsType<Remember>(two[0]);
        Assert.IsType<Refused>(two[1]);
        Assert.Equal(new Forget(2), Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"vergessen","nr":2}]"""), Context(notes: 2))));
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"vergessen","nr":3}]"""), Context(notes: 2))));
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"vergessen","nr":"1"}]"""), Context(notes: 2))));

        // At most three, unknown kinds and non-lists fall away, control characters are cleaned.
        Assert.Equal(3, CoachRules.CheckActions(Actions("""[{"art":"festhalten","text":"a1 b"},{"art":"festhalten","text":"a2 b"},{"art":"festhalten","text":"a3 b"},{"art":"festhalten","text":"a4 b"}]"""), Context()).Count);
        Assert.Empty(CoachRules.CheckActions(Actions("""[{"art":"löschen_alles"},"merken",null]"""), Context()));
        Assert.Empty(CoachRules.CheckActions(Actions("""{"art":"merken","text":"kein Array"}"""), Context()));
        Assert.Equal(new WeekGoal("Angebot fertig"), Assert.Single(CoachRules.CheckActions(Actions("[{\"art\":\"wochenziel\",\"text\":\"Angebot\\u0000   fertig\"}]"), Context())));

        // Projects: names from the list only, never a fourth active one, but parking first frees the place in the same answer.
        var projects = new[] { ("Garten", "active"), ("Keller", "active"), ("Buch", "active"), ("Podcast", "parked") };
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"projekt_aktivieren","name":"Podcast"}]"""), Context(projects: projects))));
        var swap = CoachRules.CheckActions(Actions("""[{"art":"projekt_parken","name":"keller"},{"art":"projekt_aktivieren","name":"Podcast"},{"art":"projekt_aktivieren","name":"Keller"}]"""), Context(projects: projects));
        Assert.Equal(new ParkProject("Keller"), swap[0]);
        Assert.Equal(new ActivateProject("Podcast"), swap[1]);
        Assert.IsType<Refused>(swap[2]);
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"projekt_parken","name":"Fremd"}]"""), Context(projects: projects))));
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"projekt_aktivieren","name":"Garten"}]"""), Context(projects: projects))));

        // Money only through a placeholder from the person's own message. A number from Claude is invented and refused.
        var amounts = new Dictionary<string, string> { ["[Betrag 1]"] = "450", ["[Betrag 2]"] = "20.000" };
        Assert.Equal(new SavingsRate(45_000), Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"sparrate","betrag":"[Betrag 1]"}]"""), Context(amounts: amounts))));
        Assert.Equal(new Reserve(2_000_000), Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"ruecklage","betrag":" [Betrag 2] "}]"""), Context(amounts: amounts))));
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"sparrate","betrag":"450"}]"""), Context(amounts: amounts))));
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"sparrate","euro":450}]"""), Context(amounts: amounts))));
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"sparrate","betrag":"[Betrag 3]"}]"""), Context(amounts: amounts))));
        Assert.Equal(new SavingsTarget("Urlaub", 2_000_000), Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"sparziel_ziel","ziel":"urlaub","betrag":"[Betrag 2]"}]"""), Context(savings: ["Urlaub"], amounts: amounts))));
        Assert.IsType<Refused>(Assert.Single(CoachRules.CheckActions(Actions("""[{"art":"sparziel_ziel","ziel":"Auto","betrag":"[Betrag 2]"}]"""), Context(savings: ["Urlaub"], amounts: amounts))));

        Assert.Equal("✓ Gespeichert: Sparrate ist jetzt 450 € pro Monat.", CoachRules.Confirmation(new SavingsRate(45_000)));
        Assert.StartsWith("Nicht geändert: ", CoachRules.Confirmation(new Refused("x")), StringComparison.Ordinal);
    }

    [Fact]
    public void Patterns_warnings_and_the_body_line_come_from_Life()
    {
        Assert.Empty(CoachRules.Patterns(new PatternInput(2, [], [], [], null)));
        var lines = CoachRules.Patterns(new PatternInput(2, ["Garten", "Keller", "Buch"], ["Steuer"], [(15, 30), (60, 130), (60, 70)], 125));
        Assert.Equal(3, lines.Count);
        Assert.StartsWith("Neue-Idee-Brille: 2 neue Ideen, während Garten und Keller stockt.", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("Aufschieben: „Steuer“", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("Zeitblindheit: 2 Aufgaben", lines[2], StringComparison.Ordinal);
        Assert.Contains("Hyperfokus", Assert.Single(CoachRules.Patterns(new PatternInput(0, [], [], [], 120))), StringComparison.Ordinal);
        Assert.Empty(CoachRules.Patterns(new PatternInput(0, [], [], [(15, 29)], 119)));

        Assert.True(CoachRules.Stalls("active", 10, null));
        Assert.True(CoachRules.Stalls("active", 0, 80));
        Assert.False(CoachRules.Stalls("active", 9, 60));
        Assert.False(CoachRules.Stalls("parked", 30, 90));
        Assert.Equal(["„A“ wirkt auf den Engpass und liegt seit 4 Tagen.", "„C“ wirkt auf den Engpass und liegt seit 9 Tagen."], CoachRules.BottleneckWarnings([("A", 4), ("B", 3), ("C", 9), ("D", 12)]));

        var today = new DateOnly(2026, 12, 6);
        Assert.Equal(["heute", "gestern", "vor 3 Tagen"], [CoachRules.RelativeDay(today, today), CoachRules.RelativeDay(today.AddDays(-1), today), CoachRules.RelativeDay(today.AddDays(-3), today)]);
        Assert.True(CoachRules.IsDecisive("Soll ich das Angebot annehmen?"));
        Assert.True(CoachRules.IsDecisive(new string('x', 280)));
        Assert.False(CoachRules.IsDecisive("Was jetzt?"));

        var body = CoachRules.BodyLine(1, 3, 40, 0, "müde", true, true);
        Assert.Contains("Kraft 1 von 3", body, StringComparison.Ordinal);
        Assert.Contains("Erholung laut Morgenfrage: müde", body, StringComparison.Ordinal);
        Assert.Contains("mehrere kurze Nächte", body, StringComparison.Ordinal);
        Assert.DoesNotContain(" h", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conversation_does_checked_actions_and_sends_no_amount_no_name_and_no_score()
    {
        var (userId, _) = await app.SignedInAsync();
        var (stranger, _) = await app.SignedInAsync("Andere Testperson");
        Assert.Null(await Service<PeopleRepository>().AddAsync(userId, "Erika Beispiel", "friends"));
        Assert.Null(await Service<MoneyRepository>().AddPotAsync(userId, "savings", "Urlaub", "1000", null));
        var garden = await Service<ProjectRepository>().CreateAsync(userId, "Garten", "time", 4, "Beet abstecken");
        Assert.True(await Service<CheckinRepository>().SaveAsync(userId, "morning", new Dictionary<string, IReadOnlyList<string>> { ["recovery"] = ["2"] }));
        var week = CheckinRules.Areas.Select(a => (a.Code, "1")).Concat(CheckinRules.Who.Select(w => (w.Code, "1"))).ToDictionary(f => f.Item1, f => (IReadOnlyList<string>)[f.Item2]);
        Assert.True(await Service<CheckinRepository>().SaveAsync(userId, "week", week));

        string? prompt = null;
        app.Claude.Answer = p =>
        {
            prompt = p;
            return JsonNode.Parse("""
                {"text":"Gut, [Betrag 1] im Monat passt. Ruf [Person 1] an.","aktionen":[
                  {"art":"sparrate","betrag":"[Betrag 1]"},
                  {"art":"merken","text":"Rücklage soll [Betrag 2] erreichen"},
                  {"art":"wochenziel","text":"Angebot an [Person 1] schicken"}]}
                """)!.AsObject();
        };
        await Coach.ChatAsync(userId, "Setz die Sparrate auf 450 € und merk dir: Rücklage 20.000 €. Soll ich Erika Beispiel anrufen?", false);

        Assert.NotNull(prompt);
        Assert.Contains("[Betrag 1]", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("450", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("20.000", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("1000", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("1.000", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Erika", prompt, StringComparison.Ordinal);
        Assert.Contains("Erholung laut Morgenfrage: müde", prompt, StringComparison.Ordinal);
        Assert.Contains("Wohlbefinden zuletzt niedrig", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("WHO-5", prompt, StringComparison.Ordinal);
        Assert.Contains("Garten: 0 von 4 Stunden", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(DateTime.UtcNow.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), prompt, StringComparison.Ordinal);

        var messages = (await Coach.ViewAsync(userId)).Messages;
        Assert.Equal("me", messages[0].Role);
        Assert.Equal("Gut, 450 € im Monat passt. Ruf Erika Beispiel an.", messages[1].Text);
        Assert.Equal(
            ["✓ Gespeichert: Sparrate ist jetzt 450 € pro Monat.", "✓ Gemerkt: Rücklage soll 20.000 € erreichen", "✓ Wochenziel gesetzt: Angebot an Erika Beispiel schicken"],
            messages.Where(m => m.Role == "life").Select(m => m.Text));
        Assert.Equal(45_000, (await Service<MoneyRepository>().OverviewAsync(userId)).Profile.SavingsRate);
        Assert.Equal("Angebot an Erika Beispiel schicken", (await Service<Life.Web.Compass.CompassRepository>().LifelineAsync(userId)).Single(l => l.Level.Code == "week").Goal);
        Assert.Equal("Rücklage soll 20.000 € erreichen", Assert.Single(await Coach.NotesAsync(userId)).Text);

        // The note carries the amount now; the next prompt masks it again. Parking a project goes through the project rules.
        app.Claude.Answer = p =>
        {
            prompt = p;
            return JsonNode.Parse("""{"text":"Geparkt.","aktionen":[{"art":"projekt_parken","name":"Garten"}]}""")!.AsObject();
        };
        await Coach.ChatAsync(userId, "Park den Garten.", false);
        Assert.Contains("1. Rücklage soll [Betrag", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("20.000", prompt, StringComparison.Ordinal);
        Assert.Equal("parked", (await Service<ProjectRepository>().FindAsync(userId, garden))!.Status);
        Assert.Equal("✓ Geparkt: „Garten“.", (await Coach.ViewAsync(userId)).Messages[^1].Text);

        // The other person sees nothing of it.
        Assert.Empty((await Coach.ViewAsync(stranger)).Messages);
        Assert.Empty(await Coach.NotesAsync(stranger));
        var foreign = await Service<Database>().AsUserAsync(stranger, (connection, transaction) => connection.ExecuteScalarAsync<long>("select count(*) from coach_messages", transaction: transaction));
        Assert.Equal(0, foreign);
        Assert.False(await Coach.RemoveNoteAsync(stranger, (await Coach.NotesAsync(userId))[0].Id));

        // An amount Claude makes up is refused, and Claude down leaves a line from Life.
        app.Claude.Answer = _ => JsonNode.Parse("""{"text":"Mach ich.","aktionen":[{"art":"ruecklage","betrag":"5000"}]}""")!.AsObject();
        await Coach.ChatAsync(userId, "Wie viel Rücklage hab ich?", false);
        Assert.StartsWith("Nicht geändert: Nenn mir den Betrag", (await Coach.ViewAsync(userId)).Messages[^1].Text, StringComparison.Ordinal);
        app.Claude.Answer = _ => throw new ClaudeUnavailableException("weg");
        await Coach.ChatAsync(userId, "Noch da?", true);
        Assert.Equal(("life", "Der Coach ist gerade nicht erreichbar. Versuch es gleich noch einmal."), ((await Coach.ViewAsync(userId)).Messages[^1].Role, (await Coach.ViewAsync(userId)).Messages[^1].Text));
        app.Claude.Answer = _ => [];
        await Coach.ChatAsync(userId, "   ", false);
        Assert.Equal("Noch da?", (await Coach.ViewAsync(userId)).Messages[^2].Text);
    }

    [Fact]
    public async Task The_sentence_of_the_day_is_written_once_in_the_background()
    {
        var (userId, _) = await app.SignedInAsync();
        await Coach.RequestDayAsync(userId, "morning");
        await Coach.RequestDayAsync(userId, "noon");
        var waiting = await Coach.WaitingAsync();
        var mine = Assert.Single(waiting, w => w.UserId == userId);
        Assert.Equal("morning", mine.Kind);

        app.Claude.Answer = _ => JsonNode.Parse("""{"text":"Heute zählt das Angebot. Fang um 9 Uhr an.","geste":"Schreib [Person 1] eine Karte."}""")!.AsObject();
        await Coach.WriteDayAsync(userId, DateOnly.FromDateTime(mine.Day), "morning");
        var morning = (await Coach.ViewAsync(userId)).Morning!;
        Assert.Equal(("done", "Heute zählt das Angebot. Fang um 9 Uhr an."), (morning.Status, morning.Text));
        Assert.DoesNotContain(await Coach.WaitingAsync(), w => w.UserId == userId);

        // A second write without a request changes nothing.
        app.Claude.Answer = _ => JsonNode.Parse("""{"text":"Anders."}""")!.AsObject();
        await Coach.WriteDayAsync(userId, DateOnly.FromDateTime(mine.Day), "morning");
        Assert.Equal("Heute zählt das Angebot. Fang um 9 Uhr an.", (await Coach.ViewAsync(userId)).Morning!.Text);

        // Claude down: failed, the page says so.
        await Coach.RequestDayAsync(userId, "evening");
        app.Claude.Answer = _ => throw new ClaudeUnavailableException("weg");
        await Coach.WriteDayAsync(userId, DateOnly.FromDateTime(mine.Day), "evening");
        Assert.Equal("failed", (await Coach.ViewAsync(userId)).Evening!.Status);
        app.Claude.Answer = _ => [];
    }

    [Fact]
    public async Task The_coach_page_works_as_plain_forms_and_shows_Life_s_warnings()
    {
        var (userId, client) = await app.SignedInAsync();
        await Service<Database>().AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(
            "insert into items (user_id, text, status, category, pile, created_at) values (@UserId, 'Erfundener Engpass-Schritt', 'sorted', 'bottleneck', 'week', now() - interval '6 days')",
            new { UserId = userId }, transaction));
        var page = await client.GetAsync(new Uri("/coach", UriKind.Relative));
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("„Erfundener Engpass-Schritt“ wirkt auf den Engpass und liegt seit 6 Tagen.", html, StringComparison.Ordinal);
        Assert.Contains("Was der Coach weiß · 0", html, StringComparison.Ordinal);
        client.DefaultRequestHeaders.Add("Cookie", page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-life-csrf=", StringComparison.Ordinal)).Split(';')[0]);
        var token = TokenPattern().Match(html).Groups[1].Value;

        app.Claude.Answer = _ => JsonNode.Parse("""{"text":"Fünf Minuten am Engpass, dann Pause.","aktionen":[{"art":"merken","text":"Mag kurze Antworten"}]}""")!.AsObject();
        var sent = await client.PostAsync(new Uri("/coach?handler=Chat", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string> { ["message"] = "Was jetzt?", ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        html = await client.GetStringAsync(new Uri("/coach", UriKind.Relative));
        Assert.Contains("<li class=\"chat-me\">", html, StringComparison.Ordinal);
        Assert.Contains("Fünf Minuten am Engpass, dann Pause.", html, StringComparison.Ordinal);
        Assert.Contains("✓ Gemerkt: Mag kurze Antworten", html, StringComparison.Ordinal);
        Assert.Contains("Was der Coach weiß · 1", html, StringComparison.Ordinal);

        var note = (await Coach.NotesAsync(userId)).Single();
        await client.PostAsync(new Uri("/coach?handler=Forget", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = note.Id.ToString(), ["__RequestVerificationToken"] = token }));
        Assert.Empty(await Coach.NotesAsync(userId));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(new Uri("/coach?handler=Chat", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string> { ["message"] = "ohne Token" }))).StatusCode);
        Assert.Contains("href=\"/coach\"", await client.GetStringAsync(new Uri("/plan", UriKind.Relative)), StringComparison.Ordinal);
        app.Claude.Answer = _ => [];
    }
}
