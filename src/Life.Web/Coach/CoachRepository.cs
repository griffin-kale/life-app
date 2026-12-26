using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Body;
using Life.Web.Calendar;
using Life.Web.Checkins;
using Life.Web.Claude;
using Life.Web.Compass;
using Life.Web.Data;
using Life.Web.Money;
using Life.Web.People;
using Life.Web.Projects;
using Life.Web.Security;
using Life.Web.Whoop;

namespace Life.Web.Coach;

public sealed record CoachNote(Guid Id, string Text, DateTime CreatedAt);

public sealed record CoachMessage(string Role, string Text, bool Expert, DateTime CreatedAt);

public sealed record CoachDay(string Kind, string Status, string? Text, string? Gesture);

/// <summary>What the coach page shows: Life's warnings, the sentence of the day, today's conversation and the notes.</summary>
public sealed record CoachView(IReadOnlyList<string> Warnings, CoachDay? Morning, CoachDay? Evening, IReadOnlyList<CoachMessage> Messages, IReadOnlyList<CoachNote> Notes);

/// <summary>What Life knows for one prompt, and the warnings to show on screen (those may carry amounts; Claude gets its own lines).</summary>
internal sealed record CoachGround(IReadOnlyList<string> Lines, IReadOnlyList<string> Warnings, IReadOnlyList<CoachNote> Notes);

/// <summary>
/// The coach in the pocket (Life 0.40): a sentence for the day after the morning check-in, a look back after the evening one,
/// and a conversation with checked actions. Warnings and patterns Life computes itself. Everything for Claude passes the
/// pseudonymizer; health values go as counts and words, money as counts, typed amounts as placeholders.
/// </summary>
public sealed class CoachRepository(
    Database database,
    ClaudeClient claude,
    BerlinClock clock,
    CompassRepository compass,
    ProjectRepository projects,
    TodayRepository today,
    BodyRepository body,
    MoneyRepository money,
    PeopleRepository people,
    CalendarRepository calendar,
    WhoopRepository whoop,
    Life.Web.Seasons.SeasonRepository seasons,
    TimeProvider time)
{
    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    // ---------- Notes ----------

    public async Task<IReadOnlyList<CoachNote>> NotesAsync(Guid userId, CancellationToken cancellationToken = default)
        => [.. await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<CoachNote>(new CommandDefinition(
            "select id as Id, text as Text, created_at as CreatedAt from coach_notes where user_id = @UserId order by created_at, id",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];

    public async Task<bool> RemoveNoteAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from coach_notes where id = @Id and user_id = @UserId", new { UserId = userId, Id = id }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    // ---------- Page ----------

    public async Task<CoachView> ViewAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var ground = await GroundAsync(userId, cancellationToken).ConfigureAwait(false);
        var (days, messages) = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var d = await connection.QueryAsync<CoachDay>(new CommandDefinition(
                "select kind as Kind, status as Status, text as Text, gesture as Gesture from coach_days where user_id = @UserId and day = @Day",
                new { UserId = userId, Day = Date(clock.Today) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var m = await connection.QueryAsync<CoachMessage>(new CommandDefinition(
                "select role as Role, text as Text, expert as Expert, created_at as CreatedAt from coach_messages where user_id = @UserId and day = @Day order by id",
                new { UserId = userId, Day = Date(clock.Today) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return (d.ToList(), m.ToList());
        }, cancellationToken).ConfigureAwait(false);
        return new CoachView(ground.Warnings, days.FirstOrDefault(d => d.Kind == "morning"), days.FirstOrDefault(d => d.Kind == "evening"), messages, ground.Notes);
    }

    // ---------- Sentence of the day ----------

    /// <summary>After a check-in: the coach writes the sentence of the day in the background. A second check-in asks again.</summary>
    public Task<int> RequestDayAsync(Guid userId, string kind, CancellationToken cancellationToken = default)
        => kind is not ("morning" or "evening") ? Task.FromResult(0)
            : database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                """
                insert into coach_days (user_id, day, kind) values (@UserId, @Day, @Kind)
                on conflict (user_id, day, kind) do update set status = 'waiting', requested_at = now()
                """,
                new { UserId = userId, Day = Date(clock.Today), Kind = kind }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Who waits for a sentence. Read in the writer's own narrow context.</summary>
    public async Task<IReadOnlyList<(Guid UserId, DateTime Day, string Kind)>> WaitingAsync(CancellationToken cancellationToken = default)
        => [.. await database.InContextAsync([(DbContextKey.Worker, "coach")], (connection, transaction) => connection.QueryAsync<(Guid, DateTime, string)>(new CommandDefinition(
            "select user_id, day, kind from coach_days where status = 'waiting' order by requested_at limit 20", transaction: transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];

    /// <summary>Writes the sentence. Only today's is written; an old request ends as failed. Without Claude the warnings stay on the page.</summary>
    public async Task WriteDayAsync(Guid userId, DateOnly day, string kind, CancellationToken cancellationToken = default)
    {
        // Claim the request first: a crash leaves it failed, never waiting forever.
        var claimed = await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update coach_days set status = 'failed' where user_id = @UserId and day = @Day and kind = @Kind and status = 'waiting'",
            new { UserId = userId, Day = Date(day), Kind = kind }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        if (claimed == 0)
        {
            return;
        }

        string? text = null;
        string? gesture = null;
        if (day == clock.Today)
        {
            var ground = await GroundAsync(userId, cancellationToken).ConfigureAwait(false);
            var prompt = string.Join("\n\n", [
                kind == "morning" ? "COACH MORGEN" : "COACH ABEND",
                .. ground.Lines,
                kind == "morning"
                    ? "Antworte nur mit JSON: {\"text\": string (2 bis 3 Sätze, höchstens 280 Zeichen: worauf es heute ankommt, mit Bezug auf Erholung, Training, Engpass und Projekte; ist freie Zeit im Kalender bekannt, nenn für das Wichtigste eine Uhrzeit in einer Lücke und plane nie in Familienzeit), \"geste\": string (eine kleine, konkrete Geste für einen der genannten Menschen oder die Familie, höchstens 10 Minuten, höchstens 140 Zeichen; leer, wenn niemand genannt ist)}"
                    : "Antworte nur mit JSON: {\"text\": string (Rückblick auf heute in 2 bis 3 Sätzen, höchstens 320 Zeichen: was du in den Antworten siehst, ein Muster der letzten Tage, falls eines da ist, und ein Satz zum Plan für morgen)}",
            ]);
            try
            {
                var (masked, amounts) = CoachRules.MaskAmounts(prompt);
                var answer = await claude.AskJsonAsync(userId, masked, kind == "morning" ? ClaudeModel.Deep : ClaudeModel.Standard, 700, cancellationToken).ConfigureAwait(false);
                text = CoachRules.RestoreAmounts(CoachRules.Clean(String(answer["text"]), 400), amounts);
                gesture = kind == "morning" ? CoachRules.RestoreAmounts(CoachRules.Clean(String(answer["geste"]), 200), amounts) : "";
            }
            catch (ClaudeUnavailableException)
            {
                // The warnings stay; the page says the coach could not write.
            }
        }

        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update coach_days set status = @Status, text = @Text, gesture = @Gesture where user_id = @UserId and day = @Day and kind = @Kind",
            new { UserId = userId, Day = Date(day), Kind = kind, Status = string.IsNullOrEmpty(text) ? "failed" : "done", Text = string.IsNullOrEmpty(text) ? null : text, Gesture = string.IsNullOrEmpty(gesture) ? null : gesture },
            transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
    }

    private static string String(JsonNode? node) => node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String ? value.GetValue<string>() : "";

    // ---------- Conversation ----------

    /// <summary>
    /// A message to the coach. Claude gets the ground, the notes and the conversation of seven days with amounts as placeholders.
    /// Proposed actions are checked and done by Life, which writes the confirmation itself.
    /// </summary>
    public async Task ChatAsync(Guid userId, string? message, bool expert, CancellationToken cancellationToken = default)
    {
        var text = CoachRules.Clean(message, expert ? CoachRules.MaxExpertMessage : CoachRules.MaxMessage);
        if (text.Length == 0)
        {
            return;
        }

        await AddMessageAsync(userId, "me", text, expert, cancellationToken).ConfigureAwait(false);
        var ground = await GroundAsync(userId, cancellationToken).ConfigureAwait(false);
        var conversation = await ConversationAsync(userId, cancellationToken).ConfigureAwait(false);
        var list = await projects.ListAsync(userId, cancellationToken).ConfigureAwait(false);
        var savings = (await money.OverviewAsync(userId, cancellationToken).ConfigureAwait(false)).Savings.Select(p => p.Name).ToList();
        var seasonRunning = await seasons.CurrentAsync(userId, cancellationToken).ConfigureAwait(false) is not null;
        var prompt = string.Join("\n\n", [
            expert ? "COACH EXPERTENMEINUNG" : "COACH GESPRÄCH",
            .. ground.Lines,
            expert
                ? "Peter bittet ausdrücklich um eine Expertenmeinung. Denk gründlich nach wie ein erfahrener Berater: Lage einordnen, die zwei, drei entscheidenden Punkte abwägen, eine klare Empfehlung mit Begründung und dem nächsten Schritt. Bis zu 10 Sätze, kurze Absätze erlaubt, keine Überschriften. Sag offen, wo du unsicher bist. Bei Gesundheit keine Diagnosen, bei Geld und Recht kein Ersatz für Fachleute."
                : "Peter schreibt dir direkt. Antworte wie ein guter Coach im Gespräch: 1 bis 4 Sätze, konkret, mit einem nächsten Schritt, wenn es passt. Keine Listen, keine Überschriften. Bei Gesundheit keine Diagnosen; bei anhaltenden Beschwerden rätst du zu ärztlichem Rat.",
            "Gespräch der letzten Tage (das Letzte ist Peters neue Nachricht):\n" + conversation,
            savings.Count > 0 ? "Sparziele (nur Namen): " + string.Join(", ", savings) : "Sparziele: noch keine angelegt.",
            seasonRunning ? "Eine Saison läuft gerade, saison_vorschlag geht nicht." : "Gerade läuft keine Saison.",
            list.Count > 0 ? "Projekte mit Status: " + string.Join(", ", list.Where(p => p.Status is "active" or "parked").Select(p => $"{p.Name} ({(p.Status == "active" ? "aktiv" : "geparkt")})")) : "",
            CoachRules.Actions,
            $"Antworte nur mit JSON: {{\"text\": string (deine Antwort, höchstens {(expert ? 1500 : 500)} Zeichen), \"aktionen\": Liste (höchstens drei, sonst leer)}}",
        ]);

        // Every amount in the prompt, from the message, the conversation or the notes, leaves only as a placeholder.
        var (masked, amounts) = CoachRules.MaskAmounts(prompt);

        JsonObject answer;
        try
        {
            var model = expert || CoachRules.IsDecisive(text) ? ClaudeModel.Deep : ClaudeModel.Standard;
            answer = await claude.AskJsonAsync(userId, masked, model, expert ? 2000 : 900, cancellationToken).ConfigureAwait(false);
        }
        catch (ClaudeUnavailableException)
        {
            await AddMessageAsync(userId, "life", "Der Coach ist gerade nicht erreichbar. Versuch es gleich noch einmal.", false, cancellationToken).ConfigureAwait(false);
            return;
        }

        var reply = CoachRules.RestoreAmounts(CoachRules.Clean(String(answer["text"]), expert ? 1800 : 600), amounts);
        if (reply.Length > 0)
        {
            await AddMessageAsync(userId, "coach", reply, expert, cancellationToken).ConfigureAwait(false);
        }

        var context = new ActionContext(ground.Notes.Count, [.. list.Select(p => (p.Name, p.Status))], savings, amounts, seasonRunning);
        foreach (var checkedAction in CoachRules.CheckActions(answer["aktionen"], context))
        {
            // Texts the person keeps (notes, Today, the week goal) get their own amounts back.
            CoachAction action = checkedAction switch
            {
                Remember r => r with { Text = CoachRules.RestoreAmounts(r.Text, amounts) },
                Capture c => c with { Text = CoachRules.RestoreAmounts(c.Text, amounts) },
                WeekGoal w => w with { Text = CoachRules.RestoreAmounts(w.Text, amounts) },
                SeasonIdeas i => new SeasonIdeas([.. i.Ideas.Select(x => (x.Area, CoachRules.RestoreAmounts(x.Title, amounts)))]),
                _ => checkedAction,
            };
            var done = action is Refused ? action : await DoAsync(userId, action, ground.Notes, list, cancellationToken).ConfigureAwait(false);
            await AddMessageAsync(userId, "life", CoachRules.Confirmation(done), false, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<int> AddMessageAsync(Guid userId, string role, string text, bool expert, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into coach_messages (user_id, day, role, text, expert) values (@UserId, @Day, @Role, @Text, @Expert)",
            new { UserId = userId, Day = Date(clock.Today), Role = role, Text = text.Length > 4000 ? text[..4000] : text, Expert = expert }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>The last 40 lines of seven days, without dates: "[heute]", "[gestern]", "[vor 3 Tagen]". Life's own confirmations go along.</summary>
    private async Task<string> ConversationAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rows = await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(DateTime Day, string Role, string Text)>(new CommandDefinition(
            """
            select day, role, text from (
              select id, day, role, text from coach_messages where user_id = @UserId and day >= @From order by id desc limit 40
            ) last order by id
            """,
            new { UserId = userId, From = Date(clock.Today.AddDays(-7)) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        var lines = new List<string>();
        DateOnly? shown = null;
        foreach (var (day, role, text) in rows)
        {
            var d = DateOnly.FromDateTime(day);
            if (d != shown)
            {
                shown = d;
                lines.Add($"[{CoachRules.RelativeDay(d, clock.Today)}]");
            }

            lines.Add($"{role switch { "me" => "Peter", "coach" => "Coach", _ => "Life" }}: {text}");
        }

        return string.Join('\n', lines);
    }

    /// <summary>Does a checked action for the person of the session only. Returns what really happened.</summary>
    private async Task<CoachAction> DoAsync(Guid userId, CoachAction action, IReadOnlyList<CoachNote> notes, IReadOnlyList<Project> list, CancellationToken cancellationToken)
    {
        switch (action)
        {
            case Remember remember:
                var added = await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                    "insert into coach_notes (user_id, text) select @UserId, @Text where (select count(*) from coach_notes where user_id = @UserId) < @Max",
                    new { UserId = userId, remember.Text, Max = CoachRules.MaxNotes }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
                return added == 1 ? action : new Refused($"Der Coach weiß schon {CoachRules.MaxNotes} Dinge. Streich unten etwas.");
            case Forget forget:
                return await RemoveNoteAsync(userId, notes[forget.Number - 1].Id, cancellationToken).ConfigureAwait(false) ? action : new Refused("Diesen Punkt kennt der Coach nicht.");
            case Capture capture:
                return await today.AddAsync(userId, capture.Text, cancellationToken).ConfigureAwait(false) ? action : new Refused("Auf Heute stehen schon drei Dinge.");
            case WeekGoal goal:
                return await compass.SaveLevelAsync(userId, "week", goal.Text, null, cancellationToken).ConfigureAwait(false) ? action : new Refused("Das Wochenziel ließ sich nicht setzen.");
            case ParkProject or ActivateProject:
                var name = action is ParkProject park ? park.Name : ((ActivateProject)action).Name;
                var project = list.First(p => p.Name == name);
                try
                {
                    return await projects.ChangeAsync(userId, project.Id, new ProjectChange(Status: action is ParkProject ? "parked" : "active"), cancellationToken).ConfigureAwait(false)
                        ? action : new Refused("Das Projekt ließ sich nicht ändern.");
                }
                catch (ProjectRuleException rule)
                {
                    return new Refused(rule.Message);
                }

            case SavingsTarget target:
                var changed = await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                    "update money_pots set amount_cents = @Cents where user_id = @UserId and kind = 'savings' and active and lower(name) = lower(@Name)",
                    new { UserId = userId, Name = target.Pot, Cents = (int)Math.Min(target.Cents, 10_000_000) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
                return target.Cents > 10_000_000 ? new Refused("Ein Sparziel geht bis 100.000 €.") : changed > 0 ? action : new Refused("Das Sparziel ließ sich nicht ändern.");
            case Reserve or SavingsRate:
                var cents = action is Reserve r ? r.Cents : ((SavingsRate)action).Cents;
                if (action is SavingsRate && cents > 100_000_000)
                {
                    return new Refused("Eine Sparrate geht bis 1 Mio. €.");
                }

                await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                    action is Reserve
                        ? "insert into money_profile (user_id, reserve_cents) values (@UserId, @Cents) on conflict (user_id) do update set reserve_cents = excluded.reserve_cents"
                        : "insert into money_profile (user_id, savings_rate_cents) values (@UserId, @Cents) on conflict (user_id) do update set savings_rate_cents = excluded.savings_rate_cents",
                    new { UserId = userId, Cents = action is Reserve ? cents : (int)cents }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
                return action;
            case SeasonIdeas ideas:
                await database.AsUserAsync(userId, async (connection, transaction) =>
                {
                    await connection.ExecuteAsync(new CommandDefinition("delete from coach_season_ideas where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                    foreach (var (area, title) in ideas.Ideas)
                    {
                        await connection.ExecuteAsync(new CommandDefinition(
                            "insert into coach_season_ideas (user_id, area, title) values (@UserId, @Area, @Title)", new { UserId = userId, Area = area, Title = title.Length > 80 ? title[..80] : title }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                    }

                    return 0;
                }, cancellationToken).ConfigureAwait(false);
                return action;
            default:
                return action;
        }
    }

    /// <summary>The season goals the coach proposed, in the order of the areas.</summary>
    public async Task<IReadOnlyList<(string Area, string Title)>> SeasonIdeasAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var rows = await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(string Area, string Title)>(new CommandDefinition(
            "select area, title from coach_season_ideas where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => Life.Web.Projects.ProjectRules.Areas.Select(a => a.Code).ToList().IndexOf(r.Area))];
    }

    public Task<int> RemoveSeasonIdeaAsync(Guid userId, string? area, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from coach_season_ideas where user_id = @UserId and area = @Area", new { UserId = userId, Area = area ?? "" }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    // ---------- Ground ----------

    /// <summary>Everything the coach knows about today, as lines for Claude, plus the warnings for the screen.</summary>
    internal async Task<CoachGround> GroundAsync(Guid userId, CancellationToken cancellationToken)
    {
        var day = clock.Today;
        var notes = await NotesAsync(userId, cancellationToken).ConfigureAwait(false);
        var context = await compass.ContextLinesAsync(userId, cancellationToken).ConfigureAwait(false);
        var list = await projects.ListAsync(userId, cancellationToken).ConfigureAwait(false);
        var open = await today.OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var week = await body.WeekAsync(userId, cancellationToken).ConfigureAwait(false);
        var overview = await money.OverviewAsync(userId, cancellationToken).ConfigureAwait(false);
        var moneyLine = await money.SummaryAsync(userId, cancellationToken).ConfigureAwait(false);
        var folks = await people.OverviewAsync(userId, cancellationToken).ConfigureAwait(false);
        var sleep = (await whoop.StatusAsync(userId, day, cancellationToken).ConfigureAwait(false)).Warning;
        var facts = await FactsAsync(userId, cancellationToken).ConfigureAwait(false);

        var lingering = CoachRules.BottleneckWarnings(facts.Lingering);
        var stalled = list.Where(p => CoachRules.Stalls(p.Status, CoachRules.StallDaysOf(p.MovedAt, day), p.Percent)).Select(p => p.Name).ToList();
        var patterns = CoachRules.Patterns(new PatternInput(facts.NewIdeas, stalled, facts.Pushed, facts.Estimates, facts.RunningMinutes));
        var bodyWarnings = new List<string>();
        if (week.Missed >= 2)
        {
            bodyWarnings.Add($"{week.Missed} geplante Krafteinheiten in Folge ausgefallen.");
        }

        if (sleep is not null)
        {
            bodyWarnings.Add(sleep);
        }

        // On screen money warnings may name amounts. Claude gets the pot names only.
        var warnings = (IReadOnlyList<string>)[.. bodyWarnings, .. overview.Warnings, .. lingering];
        var claudeWarnings = (IReadOnlyList<string>)[.. bodyWarnings.Select(w => w == sleep ? "Mehrere kurze Nächte in Folge." : w), .. overview.Week.Where(w => w.State.Over).Select(w => $"Topf „{w.Pot.Name}“ ist diese Woche über dem Rahmen."), .. lingering];

        var appointments = await calendar.AvailableAsync(userId, cancellationToken).ConfigureAwait(false)
            ? CalendarRules.CoachLines(await calendar.AppointmentsAsync(userId, day, 7, cancellationToken).ConfigureAwait(false), day, clock.MinuteOfDay, [])
            : [];
        var recovery = facts.Checkins.FirstOrDefault(c => c.Day == day && c.Kind == "morning").Answers?["recovery"] is JsonValue r && r.TryGetValue<int>(out var rv)
            ? CheckinRules.Recovery.Scale.FirstOrDefault(s => s.Value == rv).Name : null;

        var lines = new List<string>
        {
            "Du bist Peters Coach: ein erfahrener Trainer und Stabschef in einem. Du kennst seine Lage der letzten Tage und sagst ihm in wenigen Sätzen, worauf es ankommt.",
            "Ton je nach Lage: Liegt ein Warnsignal vor oder geht es ihm schlecht, sprich direkt und konkret wie ein Trainer. Sonst ruhig, warm, ohne Pathos. Du-Form, Deutsch.",
            "Schreibregeln: aktive Sätze mit konkretem Subjekt, keine Floskeln, keine rhetorischen Fragen, keine Konstruktion „nicht X, sondern Y“, kein Lob ohne Anlass, keine Diagnosen.",
            $"Heute ist {clock.Weekday}.",
            notes.Count > 0 ? "Dein Merkzettel (was Peter dir gesagt hat und weiter gilt, nummeriert; nutze es, ohne es aufzuzählen):\n" + string.Join('\n', notes.Select((n, i) => $"{i + 1}. {n.Text}")) : "Dein Merkzettel ist noch leer.",
        };
        lines.AddRange(context);
        var active = list.Where(p => p.Status == "active").ToList();
        lines.Add(active.Count > 0
            ? "Aktive Projekte (höchstens drei, Ziel in Stunden pro Woche; was darauf einzahlt, kommt vor allem anderen):\n" + string.Join('\n', active.Select(p => ProjectLine(p, day)))
            : "Peter hat keine aktiven Projekte. Höchstens drei sind erlaubt (Plan → Projekte).");
        if (patterns.Count > 0)
        {
            lines.Add("Muster, die Life erkannt hat (sprich höchstens eines an, freundlich, in Peters Brillen-Sprache: „Das ist die …-Brille“):\n" + string.Join('\n', patterns.Select(p => "- " + p)));
        }

        lines.AddRange(appointments);
        lines.Add(open.Count > 0 ? "Auf Peters Heute-Liste:\n" + string.Join('\n', open.Take(5).Select(i => "- " + (i.Text.Length > 100 ? i.Text[..100] : i.Text))) : "Auf Peters Heute-Liste steht noch nichts.");
        lines.Add(claudeWarnings.Count > 0 ? "Warnsignale (von Life berechnet, sprich sie an):\n" + string.Join('\n', claudeWarnings.Select(w => "- " + w)) : "Keine Warnsignale.");
        lines.Add(CoachRules.BodyLine(week.Strength, week.StrengthGoal, week.Zone2Minutes, week.Intervals, recovery, sleep is not null, week.TrainingDayOpen));
        if (moneyLine.Length > 0)
        {
            lines.Add(moneyLine);
        }

        var due = folks.Due.Take(5).Select(p => $"{p.Person.Name} ({p.SinceText})").ToList();
        var birthdays = folks.Birthdays.Take(3).Select(p => $"{p.Person.Name} {(p.UntilBirthday == 0 ? "heute" : $"in {p.UntilBirthday} Tagen")}").ToList();
        if (due.Count > 0 || birthdays.Count > 0)
        {
            lines.Add("Menschen: " + string.Join("; ", [.. due.Count > 0 ? ["länger kein Kontakt: " + string.Join(", ", due)] : Array.Empty<string>(), .. birthdays.Count > 0 ? ["Geburtstag: " + string.Join(", ", birthdays)] : Array.Empty<string>()]));
        }

        if (facts.Checkins.Count > 0)
        {
            lines.Add("Antworten der letzten Tage (verdichtet):\n" + string.Join('\n', facts.Checkins.Select(c => CheckinLine(c.Kind, c.Day, c.Answers, day)).Where(l => l.Length > 0)));
        }

        return new CoachGround([.. lines.Where(l => l.Length > 0)], warnings, notes);
    }

    private static string ProjectLine(Project p, DateOnly day)
    {
        var still = CoachRules.StallDaysOf(p.MovedAt, day);
        var german = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        var parts = new List<string> { $"- {p.Name}: {(Math.Round(p.MinutesThisWeek / 6.0) / 10).ToString("0.#", german)} von {p.HoursPerWeek.ToString("0.#", german)} Stunden diese Woche" };
        if (p.NextStep.Length > 0)
        {
            parts.Add("nächster Schritt: " + p.NextStep);
        }

        if (p.Percent is { } percent)
        {
            parts.Add($"Peter schätzt {percent} % fertig");
        }

        if (still >= CoachRules.StallDays)
        {
            parts.Add($"seit {still} Tagen keine Bewegung: schlag einen Schritt von fünf Minuten vor");
        }

        if (p.Percent >= CoachRules.EightyPercent)
        {
            parts.Add("kurz vor dem Ende: frag, wer es fertig macht");
        }

        return string.Join(" | ", parts);
    }

    /// <summary>A check-in as words: the scale labels and the codes of what cost strength. Free text and the WHO-5 score stay in Life.</summary>
    private static string CheckinLine(string kind, DateOnly day, JsonObject? answers, DateOnly today)
    {
        if (answers is null)
        {
            return "";
        }

        string? Label(ScaleQuestion question) => answers[question.Code] is JsonValue v && v.TryGetValue<int>(out var n) ? question.Scale.FirstOrDefault(s => s.Value == n).Name : null;
        var when = CoachRules.RelativeDay(day, today);
        switch (kind)
        {
            case "morning":
                return Label(CheckinRules.Recovery) is { } recovery ? $"{when} morgens: Erholung {recovery}" : "";
            case "evening" when answers["day"] is null:
                // Only the evening routine: its answer is free text and stays in Life.
                return "";
            case "evening":
                var drains = answers["drains"] is JsonArray list ? list.Select(d => CheckinRules.Drains.FirstOrDefault(x => x.Code == d?.ToString()).Name).Where(n => n is not null).ToList() : [];
                return $"{when} abends: Tag {Label(CheckinRules.Day) ?? "ohne Antwort"}{(drains.Count > 0 ? "; Kraft gekostet: " + string.Join(", ", drains) : "")}";
            case "week":
                var areas = CheckinRules.Areas.Select(a => Label(a) is { } l ? $"{a.Text.Split(':')[0]} {l}" : null).Where(a => a is not null).ToList();
                var who = CheckinRules.Who5(answers);
                return $"Wochenrückblick {when}: {string.Join(", ", areas)}{(who is not null && who < CheckinRules.WhoLow ? "; Wohlbefinden zuletzt niedrig" : "")}";
            default:
                return "";
        }
    }

    private sealed record Facts(
        IReadOnlyList<(string Text, int Days)> Lingering,
        int NewIdeas,
        IReadOnlyList<string> Pushed,
        IReadOnlyList<(int Estimated, int Actual)> Estimates,
        int? RunningMinutes,
        IReadOnlyList<(string Kind, DateOnly Day, JsonObject? Answers)> Checkins);

    /// <summary>The numbers behind warnings and patterns, in one transaction.</summary>
    private Task<Facts> FactsAsync(Guid userId, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var day = clock.Today;
            CommandDefinition Command(string sql) => new(sql, new { UserId = userId, Today = Date(day), From = Date(day.AddDays(-8)) }, transaction, cancellationToken: cancellationToken);
            var lingering = await connection.QueryAsync<(string Text, DateTime Created)>(Command(
                """
                select coalesce(next_step, title, left(text, 80)), created_at from items
                where user_id = @UserId and status = 'sorted' and (category = 'bottleneck' or leverage = 3) and pile in ('now', 'week')
                order by created_at limit 5
                """)).ConfigureAwait(false);
            var ideas = await connection.ExecuteScalarAsync<int>(Command(
                "select count(*)::int from items where user_id = @UserId and category = 'idea' and created_at > now() - interval '48 hours'")).ConfigureAwait(false);
            var pushed = await connection.QueryAsync<string>(Command(
                """
                select coalesce(i.next_step, i.title, left(i.text, 60)) from corrections c join items i on i.id = c.item_id
                where c.user_id = @UserId and c.from_pile = 'now' and c.to_pile = 'week' and i.status = 'sorted' and c.created_at > now() - interval '21 days'
                group by i.id, 1 having count(*) >= 3 limit 3
                """)).ConfigureAwait(false);
            var estimates = await connection.QueryAsync<(int Estimated, int Actual)>(Command(
                """
                select i.effort_minutes, coalesce(sum(f.minutes), 0)::int from items i join focus_blocks f on f.item_id = i.id and f.user_id = i.user_id
                where i.user_id = @UserId and i.status = 'done' and i.effort_minutes > 0 and i.done_at > now() - interval '14 days' group by i.id, i.effort_minutes
                """)).ConfigureAwait(false);
            var running = await connection.QuerySingleOrDefaultAsync<DateTime?>(Command(
                "select started_at from focus_blocks where user_id = @UserId and kind = 'stopwatch' and ended_at is null and paused_at is null")).ConfigureAwait(false);
            var checkins = await connection.QueryAsync<(string Kind, DateTime Day, string Answers)>(Command(
                "select kind, day, answers::text from checkins where user_id = @UserId and day >= @From order by day, kind")).ConfigureAwait(false);
            var now = time.GetUtcNow();
            return new Facts(
                [.. lingering.Select(l => (l.Text, day.DayNumber - DateOnly.FromDateTime(l.Created).DayNumber))],
                ideas,
                [.. pushed],
                [.. estimates],
                running is { } started ? (int)(now - new DateTimeOffset(DateTime.SpecifyKind(started, DateTimeKind.Utc))).TotalMinutes : null,
                [.. checkins.Select(c => (c.Kind, DateOnly.FromDateTime(c.Day), JsonNode.Parse(c.Answers) as JsonObject))]);
        }, cancellationToken);
}
