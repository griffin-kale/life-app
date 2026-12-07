using System.Globalization;
using System.Text.Json.Nodes;
using Npgsql;

namespace Life.Migrator.Move;

/// <summary>Why the move did not start. The message is meant for Peter.</summary>
public sealed class MoveRefusedException : Exception
{
    public MoveRefusedException()
    {
    }

    public MoveRefusedException(string message)
        : base(message)
    {
    }

    public MoveRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Counts per table: rows taken over and rows left behind. Never any content.</summary>
public sealed class MoveReport
{
    private readonly SortedDictionary<string, (int Taken, int Left)> tables = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> notes = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, (int Taken, int Left)> Tables => tables;

    public IReadOnlyDictionary<string, int> Notes => notes;

    public int Taken(string table) => tables.GetValueOrDefault(table).Taken;

    public int Left(string table) => tables.GetValueOrDefault(table).Left;

    internal void Take(string table)
    {
        var (taken, left) = tables.GetValueOrDefault(table);
        tables[table] = (taken + 1, left);
    }

    internal void Leave(string table)
    {
        var (taken, left) = tables.GetValueOrDefault(table);
        tables[table] = (taken, left + 1);
    }

    internal void Note(string what, int count = 1) => notes[what] = notes.GetValueOrDefault(what) + count;

    public IEnumerable<string> Lines()
    {
        foreach (var (table, (taken, left)) in tables)
        {
            yield return left == 0 ? $"{table}: {taken} übernommen" : $"{table}: {taken} übernommen, {left} ausgelassen";
        }

        foreach (var (what, count) in notes)
        {
            yield return $"Hinweis – {what}: {count}";
        }
    }
}

/// <summary>
/// Moves Peter's data from the old Life database into the new schema, once, into a database whose first person has just enrolled.
/// The old database is only read. Everything is written in one transaction as the owner role with Peter's row context;
/// a row the new checks refuse is left behind and counted. With commit false the transaction rolls back: a dry run with the same counts.
/// </summary>
public static class Mover
{
    /// <summary>The old app knew its first person by this id.</summary>
    public const string OldUser = "peter";

    private static readonly int[] EffortSteps = [15, 60, 240];
    private static readonly int[] ChallengeDays = [30, 66, 100];
    private static readonly int[] Rhythms = [7, 14, 21, 30, 60, 90];
    private static readonly int[] BufferMonths = [3, 6, 9, 12];
    private static readonly (int Work, int Break)[] BlockLengths = [(25, 5), (50, 10), (90, 20)];
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public static async Task<MoveReport> RunAsync(string oldConnectionString, string ownerConnectionString, bool commit, DateOnly today, CancellationToken cancellationToken = default)
    {
        await using var old = new NpgsqlConnection(oldConnectionString);
        await old.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var oldTransaction = await old.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        await Execute(old, oldTransaction, "set transaction read only", cancellationToken).ConfigureAwait(false);

        await using var target = new NpgsqlConnection(ownerConnectionString);
        await target.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await target.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var owner = await Scalar(target, transaction, "select owner_id from setup_state where claimed_at is not null", cancellationToken).ConfigureAwait(false) as Guid?
            ?? throw new MoveRefusedException("Noch niemand ist angemeldet. Erst in der neuen App mit dem Einrichtungscode den Passkey anlegen, dann umziehen.");
        await Execute(target, transaction, "select set_config('app.user_id', @P0, true)", cancellationToken, owner.ToString()).ConfigureAwait(false);
        var existing = await Scalar(target, transaction, """
            select (select count(*) from items) + (select count(*) from seasons) + (select count(*) from challenges)
              + (select count(*) from checkins) + (select count(*) from money_bookings) + (select count(*) from people)
            """, cancellationToken).ConfigureAwait(false);
        if (Convert.ToInt64(existing, CultureInfo.InvariantCulture) != 0)
        {
            throw new MoveRefusedException("Die neue Datenbank enthält schon Einträge. Der Umzug läuft nur einmal, in eine frische Datenbank.");
        }

        var oldPeople = await Read(old, oldTransaction, "select count(*) as n from nutzer where id = @P0", cancellationToken, OldUser).ConfigureAwait(false);
        if (Long(oldPeople[0], "n") != 1)
        {
            throw new MoveRefusedException("In der alten Datenbank fehlt Peter.");
        }

        // Older challenges and seasons may hold more than three children. Peter decided: they move whole.
        // The limits come back on before the transaction ends.
        foreach (var statement in DisableLimits)
        {
            await Execute(target, transaction, statement, cancellationToken).ConfigureAwait(false);
        }

        var move = new Move(old, oldTransaction, target, transaction, owner, today, cancellationToken);
        await move.RunAsync().ConfigureAwait(false);

        foreach (var statement in EnableLimits)
        {
            await Execute(target, transaction, statement, cancellationToken).ConfigureAwait(false);
        }

        if (commit)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }

        await oldTransaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        return move.Report;
    }

    private static readonly string[] DisableLimits =
    [
        "alter table challenge_standards disable trigger challenge_standards_limit",
        "alter table season_goals disable trigger season_goals_limit",
        "alter table routines disable trigger routines_limit",
    ];

    private static readonly string[] EnableLimits =
    [
        "alter table challenge_standards enable trigger challenge_standards_limit",
        "alter table season_goals enable trigger season_goals_limit",
        "alter table routines enable trigger routines_limit",
    ];

    private sealed class Move(NpgsqlConnection old, NpgsqlTransaction oldTransaction, NpgsqlConnection target, NpgsqlTransaction transaction, Guid owner, DateOnly today, CancellationToken cancellationToken)
    {
        private readonly Dictionary<long, Guid> projects = [];
        private readonly HashSet<Guid> items = [];
        private readonly Dictionary<long, Guid> goals = [];
        private readonly Dictionary<long, Guid> routines = [];
        private readonly List<(DateOnly Start, DateOnly? End, Dictionary<string, Guid> Standards)> challenges = [];
        private readonly Dictionary<long, Guid> people = [];
        private readonly Dictionary<long, Guid> pots = [];
        private Dictionary<string, string> settings = [];

        public MoveReport Report { get; } = new();

        public async Task RunAsync()
        {
            settings = (await ReadOld("select key, value from settings").ConfigureAwait(false)).ToDictionary(r => Str(r, "key")!, r => Str(r, "value") ?? "", StringComparer.Ordinal);
            await NamesAsync().ConfigureAwait(false);
            await ProjectsAsync().ConfigureAwait(false);
            await ItemsAsync().ConfigureAwait(false);
            await SeasonsAsync().ConfigureAwait(false);
            await ChallengesAsync().ConfigureAwait(false);
            await FocusAsync().ConfigureAwait(false);
            await CheckinsAsync().ConfigureAwait(false);
            await CoachAsync().ConfigureAwait(false);
            await BodyAsync().ConfigureAwait(false);
            await MoneyAsync().ConfigureAwait(false);
            await PeopleAsync().ConfigureAwait(false);
            await BearingsAsync().ConfigureAwait(false);
            await RestOfItAsync().ConfigureAwait(false);
        }

        private async Task NamesAsync()
        {
            var manual = new[] { "namen", $"namen:{OldUser}", "team", $"team:{OldUser}" };
            var learned = new[] { "namen_auto", $"namen_auto:{OldUser}" };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (keys, origin) in new[] { (manual, "manual"), (learned, "learned") })
            {
                foreach (var (name, kind) in MoveRules.Names(string.Join('\n', keys.Select(k => settings.GetValueOrDefault(k, "")))).Where(n => seen.Add(n.Name)))
                {
                    await Put("protected_names", """
                        insert into protected_names (user_id, name, kind, origin) values (@P0, @P1, @P2, @P3)
                        on conflict (user_id, name) do nothing
                        """, owner, name, kind, origin).ConfigureAwait(false);
                }
            }
        }

        private async Task ProjectsAsync()
        {
            var active = 0;
            foreach (var row in await ReadOld("select * from projekte where user_id = @P0 order by id", OldUser).ConfigureAwait(false))
            {
                var id = Guid.NewGuid();
                var status = MoveRules.Code(MoveRules.ProjectStatus, Str(row, "status")) ?? "parked";

                // More than three active projects do not fit; the rest waits parked.
                if (status == "active" && ++active > 3)
                {
                    status = "parked";
                    Report.Note("Projekte geparkt, weil schon drei aktiv waren");
                }

                var values = new object?[]
                {
                    id, owner, MoveRules.Between(Str(row, "name"), 2, 60), MoveRules.Code(MoveRules.Areas, Str(row, "bereich")) ?? "work", status,
                    MoveRules.Clip(Str(row, "schritt"), 140) ?? "", Math.Clamp(Dec(row, "stunden") ?? 4m, 0.5m, 40m),
                    Int(row, "prozent") is { } percent ? Math.Clamp(percent, 0, 100) : null, Bool(row, "achtzig_gefragt"),
                    MoveRules.Clip(Str(row, "abgegeben_an"), 60), Time(row, "bewegt"), Time(row, "erstellt"), Time(row, "fertig_am"),
                };
                const string sql = """
                    insert into projects (id, user_id, name, area, status, next_step, hours_per_week, percent, eighty_asked, handed_to, moved_at, created_at, done_at)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7, @P8, @P9, @P10, @P11, @P12)
                    """;
                if (values[2] is null)
                {
                    Report.Leave("projects");
                    continue;
                }

                if (await Put("projects", sql, values).ConfigureAwait(false))
                {
                    projects[Long(row, "id")!.Value] = id;
                }
            }
        }

        private async Task ItemsAsync()
        {
            var rows = await ReadOld("select * from items where user_id = @P0 order by created_at", OldUser).ConfigureAwait(false);
            foreach (var row in rows)
            {
                var id = (Guid)row["id"]!;
                var status = Bool(row, "an_coach") ? "archived" : MoveRules.Code(MoveRules.ItemStatus, Str(row, "status")) ?? "archived";
                var onToday = Bool(row, "heute_fest") && status is "new" or "sorted";
                var taken = await Put("items", """
                    insert into items (id, user_id, text, status, on_today, today_rank, created_at, updated_at, done_at, raw_text, url, type, category, wealth_kind,
                      title, title_locked, next_step, reason, core_idea, question, parked_until, leverage, effort_minutes, due_on, note, sort_error,
                      pile, pile_rank, pile_reason, piled_at, manual_day, manual_pile, owner, delegate_to, project_id, source)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7, @P8, @P9, @P10, @P11, @P12, @P13, @P14, @P15, @P16, @P17, @P18, @P19, @P20, @P21,
                      @P22, @P23, @P24, @P25, @P26, @P27, @P28, @P29, @P30, @P31, @P32, @P33, @P34, @P35)
                    """,
                    id, owner, MoveRules.Clip(Str(row, "text"), 8000), status, onToday, onToday ? Int(row, "rang") : null, Time(row, "created_at"), Time(row, "updated_at"),
                    Time(row, "erledigt_at"), MoveRules.Clip(Str(row, "roh"), 8000), MoveRules.Clip(Str(row, "url"), 2000),
                    MoveRules.Code(MoveRules.ItemTypes, Str(row, "typ")) ?? "thought", MoveRules.Code(MoveRules.Categories, Str(row, "kategorie")),
                    MoveRules.Code(MoveRules.WealthKinds, Str(row, "art")), MoveRules.Clip(Str(row, "titel"), 200), Bool(row, "titel_fest"),
                    MoveRules.Clip(Str(row, "schritt"), 300), MoveRules.Clip(Str(row, "begruendung"), 200), MoveRules.Clip(Str(row, "kern"), 1200),
                    MoveRules.Clip(Str(row, "frage"), 400), Time(row, "parken_bis"), Int(row, "hebel") is { } leverage ? Math.Clamp(leverage, 0, 3) : null,
                    Int(row, "aufwand_min") is { } effort ? MoveRules.Snap(effort, EffortSteps) : null, Day(row, "frist"), MoveRules.Clip(Str(row, "notiz"), 4000),
                    MoveRules.Clip(Str(row, "fehler"), 200), MoveRules.Code(MoveRules.Piles, Str(row, "stapel")), Int(row, "rang"),
                    MoveRules.Clip(Str(row, "grund"), 160), Time(row, "sortiert_am"), Day(row, "manuell_tag"), MoveRules.Code(MoveRules.Piles, Str(row, "manuell_stapel")),
                    MoveRules.Code(MoveRules.Owners, Str(row, "wer")) ?? "me", MoveRules.Clip(Str(row, "delegieren_an"), 60),
                    Long(row, "projekt_id") is { } project && projects.TryGetValue(project, out var projectId) ? projectId : null,
                    MoveRules.Clip(Str(row, "quelle"), 120)).ConfigureAwait(false);
                if (taken)
                {
                    items.Add(id);
                }
            }

            // Merged entries point at one that has to be there first.
            foreach (var row in rows.Where(r => r["merged_into"] is Guid into && items.Contains(into) && items.Contains((Guid)r["id"]!)))
            {
                await Execute(target, transaction, "update items set merged_into = @P0 where id = @P1", cancellationToken, row["merged_into"], row["id"]).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select * from korrekturen where user_id = @P0 order by id", OldUser).ConfigureAwait(false))
            {
                var item = (Guid)row["item_id"]!;
                var to = MoveRules.Code(MoveRules.Piles, Str(row, "zu"));
                if (!items.Contains(item) || to is null)
                {
                    Report.Leave("corrections");
                    continue;
                }

                await Put("corrections", "insert into corrections (user_id, item_id, from_pile, to_pile, created_at) values (@P0, @P1, @P2, @P3, @P4)",
                    owner, item, MoveRules.Code(MoveRules.Piles, Str(row, "von")), to, Time(row, "created_at")).ConfigureAwait(false);
            }
        }

        private async Task SeasonsAsync()
        {
            foreach (var row in await ReadOld("select * from saisons where user_id = @P0 order by start", OldUser).ConfigureAwait(false))
            {
                var id = Guid.NewGuid();
                var start = MoveRules.Monday(Day(row, "start")!.Value);
                if (!await Put("seasons", "insert into seasons (id, user_id, starts_on, ends_on, motto, created_at) values (@P0, @P1, @P2, @P3, @P4, @P5)",
                    id, owner, start, start.AddDays(83), MoveRules.Clip(Str(row, "leitsatz"), 140) ?? "", Time(row, "erstellt")).ConfigureAwait(false))
                {
                    continue;
                }

                var seasonGoals = 0;
                foreach (var goal in await ReadOld("select * from saison_ziele where saison_id = @P0 order by id", Long(row, "id")).ConfigureAwait(false))
                {
                    var goalId = Guid.NewGuid();
                    var title = MoveRules.Between(Str(goal, "titel"), 3, 140);
                    var area = MoveRules.Code(MoveRules.Areas, Str(goal, "bereich"));
                    if (title is null || area is null)
                    {
                        Report.Leave("season_goals");
                        continue;
                    }

                    if (await Put("season_goals", """
                        insert into season_goals (id, season_id, user_id, area, title, target, progress, if_text, then_text)
                        values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7, @P8)
                        """, goalId, id, owner, area, title, Int(goal, "zielwert") is { } target and >= 1 and <= 100000 ? target : null,
                        Math.Clamp(Int(goal, "stand") ?? 0, 0, 100000), MoveRules.Clip(Str(goal, "wenn"), 100) ?? "", MoveRules.Clip(Str(goal, "dann"), 140) ?? "").ConfigureAwait(false))
                    {
                        goals[Long(goal, "id")!.Value] = goalId;
                        seasonGoals++;
                    }
                }

                if (seasonGoals > 3)
                {
                    Report.Note("Saisons mit mehr als drei Zielen");
                }
            }

            foreach (var row in await ReadOld("select * from hebel where user_id = @P0 order by ziel_id, pos, id", OldUser).ConfigureAwait(false))
            {
                var id = Guid.NewGuid();
                var title = MoveRules.Between(Str(row, "titel"), 3, 100);
                if (!goals.TryGetValue(Long(row, "ziel_id")!.Value, out var goal) || title is null)
                {
                    Report.Leave("routines");
                    continue;
                }

                if (await Put("routines", "insert into routines (id, goal_id, user_id, title, kind, position) values (@P0, @P1, @P2, @P3, @P4, @P5)",
                    id, goal, owner, title, MoveRules.Code(MoveRules.RoutineKinds, Str(row, "art")) ?? "calendar", Int(row, "pos") ?? 0).ConfigureAwait(false))
                {
                    routines[Long(row, "id")!.Value] = id;
                }
            }

            foreach (var row in await ReadOld("select * from hebel_wochen where user_id = @P0 order by montag", OldUser).ConfigureAwait(false))
            {
                var rating = MoveRules.Code(MoveRules.RoutineRatings, Str(row, "bewertung"));
                if (!routines.TryGetValue(Long(row, "hebel_id")!.Value, out var routine) || rating is null)
                {
                    Report.Leave("routine_weeks");
                    continue;
                }

                await Put("routine_weeks", "insert into routine_weeks (routine_id, user_id, monday, rating) values (@P0, @P1, @P2, @P3) on conflict do nothing",
                    routine, owner, MoveRules.Monday(Day(row, "montag")!.Value), rating).ConfigureAwait(false);
            }
        }

        private async Task ChallengesAsync()
        {
            var open = false;
            foreach (var row in await ReadOld("select * from hunderter where user_id = @P0 order by start, id", OldUser).ConfigureAwait(false))
            {
                var id = Guid.NewGuid();
                var standards = MoveRules.Standards(Json(row, "standards"));
                var start = Day(row, "start")!.Value;
                var ended = Day(row, "beendet");

                // Peter's decision: a challenge with more than three standards moves as ended, so the limit of three holds for open ones.
                if (ended is null && (standards.Count > 3 || open))
                {
                    ended = today;
                    Report.Note("Challenges beim Umzug beendet");
                }

                open |= ended is null;
                if (!await Put("challenges", "insert into challenges (id, user_id, name, starts_on, days, jokers, ended_on, created_at) values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7)",
                    id, owner, MoveRules.Between(Str(row, "name"), 2, 40) ?? "Challenge", start, MoveRules.Snap(Int(row, "tage") ?? 100, ChallengeDays),
                    Math.Clamp(Int(row, "joker") ?? 10, 0, 20), ended, Time(row, "erstellt")).ConfigureAwait(false))
                {
                    continue;
                }

                var keys = new Dictionary<string, Guid>(StringComparer.Ordinal);
                foreach (var (standard, position) in standards.Select((s, i) => (s, i)))
                {
                    var standardId = Guid.NewGuid();
                    if (await Put("challenge_standards", "insert into challenge_standards (id, challenge_id, user_id, name, kind, position) values (@P0, @P1, @P2, @P3, @P4, @P5)",
                        standardId, id, owner, standard.Name, standard.Kind, position).ConfigureAwait(false))
                    {
                        keys[standard.Key] = standardId;
                    }
                }

                challenges.Add((start, ended, keys));
                var oldId = Long(row, "id");
                foreach (var joker in await ReadOld("select tag from hunderter_joker where hunderter_id = @P0 order by tag", oldId).ConfigureAwait(false))
                {
                    await Put("challenge_jokers", "insert into challenge_jokers (challenge_id, user_id, day) values (@P0, @P1, @P2) on conflict do nothing",
                        id, owner, Day(joker, "tag")).ConfigureAwait(false);
                }

                foreach (var day in await ReadOld("select * from hunderter_tage where hunderter_id = @P0 order by tag", oldId).ConfigureAwait(false))
                {
                    await DayAsync(id, standards, keys, day).ConfigureAwait(false);
                }
            }
        }

        private async Task DayAsync(Guid challenge, IReadOnlyList<OldStandard> standards, Dictionary<string, Guid> keys, Dictionary<string, object?> row)
        {
            var day = Day(row, "tag")!.Value;
            var hand = Json(row, "hand") as JsonObject;
            foreach (var standard in standards.Where(s => keys.ContainsKey(s.Key)))
            {
                var count = standard.Key == "content" && standard.Kind == "check" ? Int(row, "content") ?? 0 : MoveRules.Number(hand?[standard.Key]) ?? 0;
                if (MoveRules.Mark(count) is { } mark)
                {
                    await Put("challenge_marks", "insert into challenge_marks (standard_id, user_id, day, value) values (@P0, @P1, @P2, @P3) on conflict do nothing",
                        keys[standard.Key], owner, day, mark).ConfigureAwait(false);
                }
            }

            foreach (var task in MoveRules.LifeTasks(Json(row, "leben")))
            {
                await Put("challenge_life_tasks", "insert into challenge_life_tasks (challenge_id, user_id, day, area, text, done) values (@P0, @P1, @P2, @P3, @P4, @P5) on conflict do nothing",
                    challenge, owner, day, task.Area, task.Text, task.Done).ConfigureAwait(false);
            }

            var note = MoveRules.Clip(Str(row, "fazit"), 300);
            var brakes = (row["bremsen"] as string[] ?? []).Select(b => MoveRules.Code(MoveRules.Brakes, b)).OfType<string>().Distinct().ToArray();
            var closed = Bool(row, "abgeschlossen");
            if (note is not null || brakes.Length > 0 || closed)
            {
                await Put("challenge_days", "insert into challenge_days (challenge_id, user_id, day, note, brakes, closed_at) values (@P0, @P1, @P2, @P3, @P4, @P5) on conflict do nothing",
                    challenge, owner, day, note ?? "", brakes, EndOfDay(day)).ConfigureAwait(false);
            }
        }

        private async Task FocusAsync()
        {
            var rows = await ReadOld("select * from fokus_bloecke where user_id = @P0 order by start", OldUser).ConfigureAwait(false);
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                var started = Time(row, "start")!.Value;
                var planned = Int(row, "minuten") ?? 0;
                var pause = Int(row, "pause") ?? 0;
                var music = MoveRules.Code(MoveRules.Music, Str(row, "musik"));
                var isBlock = !Bool(row, "stoppuhr") && music is not null && BlockLengths.Contains((planned, pause));

                // Only the newest block may still run; an older one without an end ended after its planned time.
                var ended = Time(row, "ende") ?? (index < rows.Count - 1 ? started.AddMinutes(Math.Max(planned, 1)) : null);
                var pauseSeconds = Math.Max(0, Int(row, "pause_sek") ?? 0);
                int? minutes = ended is { } end ? Math.Max(0, (int)Math.Round(((end - started).TotalSeconds - pauseSeconds) / 60)) : null;
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(started, Berlin));
                Guid? standard = null;
                if (isBlock && Str(row, "bereich") is { } key)
                {
                    standard = challenges.Where(c => c.Start <= day && (c.End is null || day <= c.End)).Select(c => c.Standards.GetValueOrDefault(key)).FirstOrDefault(s => s != Guid.Empty);
                    standard = standard == Guid.Empty ? null : standard;
                }

                await Put("focus_blocks", """
                    insert into focus_blocks (user_id, item_id, project_id, title, started_at, ended_at, paused_at, pause_seconds, minutes, kind,
                      planned_minutes, break_minutes, music, music_test, rating, standard_id)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7, @P8, @P9, @P10, @P11, @P12, @P13, @P14, @P15)
                    """,
                    owner, row["item_id"] is Guid item && items.Contains(item) ? item : null,
                    Long(row, "projekt_id") is { } project && projects.TryGetValue(project, out var projectId) ? projectId : null,
                    MoveRules.Between(Str(row, "titel"), 1, 120) ?? "Fokus", started, ended, ended is null ? Time(row, "pausiert") : null, pauseSeconds, minutes,
                    isBlock ? "block" : "stopwatch", isBlock ? (short)planned : null, isBlock ? (short)pause : null, isBlock ? music : null,
                    isBlock && Bool(row, "test"), MoveRules.Code(MoveRules.FocusRatings, Str(row, "bewertung")), standard).ConfigureAwait(false);
            }
        }

        private async Task CheckinsAsync()
        {
            foreach (var row in await ReadOld("select * from checkins where user_id = @P0 order by tag", OldUser).ConfigureAwait(false))
            {
                var kind = MoveRules.Code(MoveRules.CheckinKinds, Str(row, "art"));
                var answers = kind is null || Json(row, "antworten") is not JsonObject old ? null : MoveRules.CheckinAnswers(kind, old);
                if (answers is null)
                {
                    Report.Leave("checkins");
                    continue;
                }

                var day = Day(row, "tag")!.Value;
                await Put("checkins", "insert into checkins (user_id, kind, day, answers, created_at) values (@P0, @P1, @P2, @P3::jsonb, @P4) on conflict do nothing",
                    owner, kind, kind == "week" ? MoveRules.Monday(day) : day, answers.ToJsonString(), Time(row, "created_at")).ConfigureAwait(false);
            }
        }

        private async Task CoachAsync()
        {
            foreach (var row in await ReadOld("select * from coach_merken where user_id = @P0 order by id", OldUser).ConfigureAwait(false))
            {
                if (MoveRules.Between(Str(row, "text"), 3, 200) is { } text)
                {
                    await Put("coach_notes", "insert into coach_notes (user_id, text, created_at) values (@P0, @P1, @P2)", owner, text, Time(row, "erstellt")).ConfigureAwait(false);
                }
                else
                {
                    Report.Leave("coach_notes");
                }
            }

            foreach (var row in await ReadOld("select * from coach_chat where user_id = @P0 order by id", OldUser).ConfigureAwait(false))
            {
                var role = Str(row, "rolle") switch { "ich" => "me", "coach" => "coach", _ => null };
                if (role is null || MoveRules.Clip(Str(row, "text"), 4000) is not { } text)
                {
                    Report.Leave("coach_messages");
                    continue;
                }

                await Put("coach_messages", "insert into coach_messages (user_id, day, role, text, expert, created_at) values (@P0, @P1, @P2, @P3, @P4, @P5)",
                    owner, Day(row, "tag"), role, text, Bool(row, "experte"), Time(row, "created_at")).ConfigureAwait(false);
            }
        }

        private async Task BodyAsync()
        {
            foreach (var row in await ReadOld("select * from koerper_tage where user_id = @P0 order by tag", OldUser).ConfigureAwait(false))
            {
                await Put("body_days", """
                    insert into body_days (user_id, day, sleep_minutes, sleep_performance, recovery, hrv, resting_hr, strain, updated_at)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7, @P8)
                    """, owner, Day(row, "tag"), Within(Int(row, "schlaf_min"), 0, 1440), (short?)Within(Int(row, "schlaf_leistung"), 0, 100),
                    (short?)Within(Int(row, "erholung"), 0, 100), Within(Dec(row, "hrv"), 0, 500), (short?)Within(Int(row, "ruhepuls"), 20, 250),
                    Within(Dec(row, "belastung"), 0, 21), Time(row, "updated_at")).ConfigureAwait(false);
            }

            var person = (await ReadOld("select gewicht_kg from nutzer where id = @P0", OldUser).ConfigureAwait(false))[0];
            if (Within(Dec(person, "gewicht_kg"), 30, 250) is { } weight)
            {
                await Put("body_settings", "insert into body_settings (user_id, weight_kg) values (@P0, @P1)", owner, weight).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select * from trainings where user_id = @P0 order by tag, id", OldUser).ConfigureAwait(false))
            {
                var kind = MoveRules.Code(MoveRules.Workouts, Str(row, "art"));
                var minutes = Within(Int(row, "dauer_min"), 1, 600);
                var external = MoveRules.Between(Str(row, "extern_id"), 1, 100);
                if (kind is null || minutes is null || external is null)
                {
                    Report.Leave("workouts");
                    continue;
                }

                await Put("workouts", """
                    insert into workouts (user_id, source, external_id, day, kind, minutes, zone2_minutes, sets, feedback, created_at, strain, sport)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7::jsonb, @P8::jsonb, @P9, @P10, @P11) on conflict do nothing
                    """, owner, Str(row, "quelle") == "whoop" ? "whoop" : "life", external, Day(row, "tag"), kind, minutes, Within(Int(row, "zone2_min"), 0, 600),
                    MoveRules.Sets(Json(row, "saetze")), MoveRules.Feedback(Json(row, "feedback")), Time(row, "created_at"), Within(Dec(row, "belastung"), 0, 21),
                    MoveRules.Clip(Str(row, "sport"), 60)).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select stand from training_stand where user_id = @P0", OldUser).ConfigureAwait(false))
            {
                if (Json(row, "stand") is JsonObject stand && MoveRules.TrainingPlan(stand) is { } plan)
                {
                    await Put("training_plans", """
                        insert into training_plans (user_id, block_start, sessions_per_week, volume, choice, reps, session_number)
                        values (@P0, @P1, @P2, @P3::jsonb, @P4::jsonb, @P5::jsonb, @P6)
                        """, owner, plan.BlockStart, (short)plan.SessionsPerWeek, plan.Volume, plan.Choice, plan.Reps, plan.SessionNumber).ConfigureAwait(false);
                }
                else
                {
                    Report.Leave("training_plans");
                }
            }

            foreach (var row in await ReadOld("select * from mahlzeiten where user_id = @P0 order by tag, id", OldUser).ConfigureAwait(false))
            {
                var meal = MoveRules.Code(MoveRules.Meals, Str(row, "mahlzeit"));
                var name = MoveRules.Between(Str(row, "name"), 1, 160);
                if (meal is null || name is null)
                {
                    Report.Leave("meals");
                    continue;
                }

                var kcal = Dec(row, "kcal");
                var protein = Dec(row, "protein");
                await Put("meals", """
                    insert into meals (user_id, day, meal, source, name, grams, kcal, kcal_to, protein, protein_to, carbs, fat, vegetables, created_at)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7, @P8, @P9, @P10, @P11, @P12, @P13)
                    """, owner, Day(row, "tag"), meal, Str(row, "quelle") == "barcode" ? "barcode" : "text", name,
                    Dec(row, "gramm") is { } grams && grams > 0 && grams <= 3000 ? grams : null, kcal, Dec(row, "kcal_bis") is { } kcalTo && (kcal is null || kcalTo >= kcal) ? kcalTo : null,
                    protein, Dec(row, "protein_bis") is { } proteinTo && (protein is null || proteinTo >= protein) ? proteinTo : null, Dec(row, "kh"), Dec(row, "fett"),
                    Bool(row, "gemuese"), Time(row, "created_at")).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select * from ruhe where user_id = @P0 order by tag, id", OldUser).ConfigureAwait(false))
            {
                var kind = MoveRules.Code(MoveRules.RestKinds, Str(row, "art"));
                var seconds = Within(Int(row, "dauer_sek"), 60, 10800);
                if (kind is null || seconds is null)
                {
                    Report.Leave("rest_sessions");
                    continue;
                }

                await Put("rest_sessions", "insert into rest_sessions (user_id, day, kind, seconds, created_at) values (@P0, @P1, @P2, @P3, @P4)",
                    owner, Day(row, "tag"), kind, seconds, Time(row, "created_at")).ConfigureAwait(false);
            }
        }

        private async Task MoneyAsync()
        {
            foreach (var row in await ReadOld("select * from geld_toepfe where haushalt_id = (select haushalt_id from nutzer where id = @P0) order by sortierung, id", OldUser).ConfigureAwait(false))
            {
                var id = Guid.NewGuid();
                var kind = MoveRules.Code(MoveRules.Pots, Str(row, "art"));
                var name = MoveRules.Between(Str(row, "name"), 1, 40);
                var amount = Within(Int(row, "betrag_cent"), 1, 10_000_000);
                if (kind is null || name is null || amount is null)
                {
                    Report.Leave("money_pots");
                    continue;
                }

                if (await Put("money_pots", """
                    insert into money_pots (id, user_id, name, kind, amount_cents, balance_cents, starts_on, position, active)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7, @P8)
                    """, id, owner, name, kind, amount, Math.Clamp(Int(row, "stand_cent") ?? 0, 0, 1_000_000_000), Day(row, "start"), Int(row, "sortierung") ?? 0,
                    Bool(row, "aktiv")).ConfigureAwait(false))
                {
                    pots[Long(row, "id")!.Value] = id;
                }
            }

            foreach (var row in await ReadOld("select * from geld_buchungen where haushalt_id = (select haushalt_id from nutzer where id = @P0) order by tag, id", OldUser).ConfigureAwait(false))
            {
                var cents = Within(Int(row, "cent"), 1, 10_000_000);
                var text = MoveRules.Between(Str(row, "was"), 1, 120);
                if (cents is null || text is null)
                {
                    Report.Leave("money_bookings");
                    continue;
                }

                await Put("money_bookings", "insert into money_bookings (user_id, day, cents, text, pot_id, created_at) values (@P0, @P1, @P2, @P3, @P4, @P5)",
                    owner, Day(row, "tag"), cents, text, Long(row, "topf_id") is { } pot && pots.TryGetValue(pot, out var potId) ? potId : null, Time(row, "created_at")).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select * from geld_posten where haushalt_id = (select haushalt_id from nutzer where id = @P0) order by id", OldUser).ConfigureAwait(false))
            {
                var kind = MoveRules.Code(MoveRules.MoneyItems, Str(row, "art"));
                var name = MoveRules.Between(Str(row, "name"), 1, 60);
                var cents = Within(Int(row, "cent"), 1, 100_000_000);
                if (kind is null || name is null || cents is null)
                {
                    Report.Leave("money_items");
                    continue;
                }

                await Put("money_items", "insert into money_items (user_id, kind, name, cents) values (@P0, @P1, @P2, @P3)", owner, kind, name, cents).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select * from geld_profil where haushalt_id = (select haushalt_id from nutzer where id = @P0)", OldUser).ConfigureAwait(false))
            {
                await Put("money_profile", "insert into money_profile (user_id, reserve_cents, savings_rate_cents, buffer_months) values (@P0, @P1, @P2, @P3)",
                    owner, (long)Math.Max(0, Int(row, "ruecklage_cent") ?? 0), Math.Clamp(Int(row, "sparrate_cent") ?? 0, 0, 100_000_000),
                    (short)MoveRules.Snap(Int(row, "puffer_monate") ?? 12, BufferMonths)).ConfigureAwait(false);
            }
        }

        private async Task PeopleAsync()
        {
            foreach (var row in await ReadOld("select * from personen where user_id = @P0 order by id", OldUser).ConfigureAwait(false))
            {
                var id = Guid.NewGuid();
                var circle = MoveRules.Code(MoveRules.Circles, Str(row, "kreis"));
                var name = MoveRules.Between(Str(row, "name"), 2, 60);
                if (circle is null || name is null)
                {
                    Report.Leave("people");
                    continue;
                }

                if (await Put("people", "insert into people (id, user_id, name, circle, birthday, rhythm_days, created_at) values (@P0, @P1, @P2, @P3, @P4, @P5, @P6)",
                    id, owner, name, circle, Day(row, "geburtstag"), (short)MoveRules.Snap(Int(row, "takt_tage") ?? 21, Rhythms), Time(row, "created_at")).ConfigureAwait(false))
                {
                    people[Long(row, "id")!.Value] = id;
                    if (!string.IsNullOrWhiteSpace(Str(row, "notiz")))
                    {
                        Report.Note("Notizen zu Menschen, die das neue Schema nicht kennt");
                    }
                }
            }

            foreach (var row in await ReadOld("select * from kontakte where user_id = @P0 order by tag, id", OldUser).ConfigureAwait(false))
            {
                var kind = MoveRules.Code(MoveRules.Contacts, Str(row, "art"));
                if (!people.TryGetValue(Long(row, "person_id")!.Value, out var person) || kind is null)
                {
                    Report.Leave("contacts");
                    continue;
                }

                await Put("contacts", "insert into contacts (person_id, user_id, day, kind, minutes, item_id, created_at) values (@P0, @P1, @P2, @P3, @P4, @P5, @P6)",
                    person, owner, Day(row, "tag"), kind, Within(Int(row, "minuten"), 1, 1440), row["item_id"] is Guid item && items.Contains(item) ? item : null,
                    Time(row, "created_at")).ConfigureAwait(false);
            }
        }

        private async Task BearingsAsync()
        {
            foreach (var row in await ReadOld("select * from lebenslinie where user_id = @P0", OldUser).ConfigureAwait(false))
            {
                var level = MoveRules.Code(MoveRules.Lifeline, Str(row, "stufe"));
                if (level is null)
                {
                    Report.Leave("lifeline");
                    continue;
                }

                await Put("lifeline", "insert into lifeline (user_id, level, goal, work, changed_at) values (@P0, @P1, @P2, @P3, @P4)",
                    owner, level, MoveRules.Clip(Str(row, "ziel"), 300) ?? "", MoveRules.Clip(Str(row, "arbeit"), 200) ?? "", Time(row, "geaendert")).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select * from standort where user_id = @P0 order by id", OldUser).ConfigureAwait(false))
            {
                var stage = Int(row, "etappe") ?? 0;
                if (stage is < 1 or > 3 || Json(row, "antworten") is not JsonObject answers)
                {
                    Report.Leave("assessments");
                    continue;
                }

                var (summary, suggestions, evaluated) = MoveRules.Evaluation(Json(row, "auswertung") as JsonObject);
                await Put("assessments", "insert into assessments (user_id, stage, answers, summary, suggestions, evaluated, created_at) values (@P0, @P1, @P2::jsonb, @P3, @P4::jsonb, @P5, @P6)",
                    owner, (short)stage, MoveRules.AssessmentAnswers(answers).ToJsonString(), summary ?? "", suggestions.ToJsonString(), evaluated, Time(row, "created_at")).ConfigureAwait(false);
            }

            if (ParseObject(settings.GetValueOrDefault($"stand:{OldUser}")) is { } stand)
            {
                var bearings = MoveRules.Bearings(stand);
                if (bearings != new BearingValues(null, null, null, null, null))
                {
                    await Put("bearings", "insert into bearings (user_id, focus_area, focus_text, values_text, aside_text, derivation) values (@P0, @P1, @P2, @P3, @P4, @P5)",
                        owner, bearings.FocusArea, bearings.FocusText ?? "", bearings.ValuesText ?? "", bearings.AsideText ?? "", bearings.Derivation ?? "").ConfigureAwait(false);
                }

                var ratings = MoveRules.Ratings(stand);
                foreach (var rating in ratings)
                {
                    await Put("area_rating_history", "insert into area_rating_history (user_id, rated_on, area, value) values (@P0, @P1, @P2, @P3) on conflict do nothing",
                        owner, rating.Day, rating.Area, (short)rating.Value).ConfigureAwait(false);
                }

                foreach (var latest in ratings.GroupBy(r => r.Area).Select(g => g.Last()))
                {
                    await Put("area_ratings", "insert into area_ratings (user_id, area, value, rated_at) values (@P0, @P1, @P2, @P3)",
                        owner, latest.Area, (short)latest.Value, EndOfDay(latest.Day)).ConfigureAwait(false);
                }
            }

            var bottleneck = MoveRules.Bottleneck(settings.GetValueOrDefault($"kontext:{OldUser}"));
            var onboarded = MoveRules.Text(ParseObject(settings.GetValueOrDefault($"einrichten:{OldUser}"))?["fertig"]) is { } done
                && DateOnly.TryParseExact(done, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : (DateOnly?)null;
            if (bottleneck is not null || onboarded is not null)
            {
                await Put("compass", "insert into compass (user_id, bottleneck_area, bottleneck_text, onboarded_on) values (@P0, @P1, @P2, @P3)",
                    owner, bottleneck?.Area, bottleneck?.Text ?? "", onboarded).ConfigureAwait(false);
            }

            if (ParseObject(settings.GetValueOrDefault($"meilensteine:{OldUser}")) is { } milestones)
            {
                foreach (var (code, reached) in MoveRules.Milestones(milestones))
                {
                    await Put("milestones", "insert into milestones (user_id, code, reached_on) values (@P0, @P1, @P2) on conflict do nothing", owner, code, reached).ConfigureAwait(false);
                }
            }
        }

        private async Task RestOfItAsync()
        {
            foreach (var row in await ReadOld("select * from kalender where user_id = @P0", OldUser).ConfigureAwait(false))
            {
                var href = MoveRules.Between(Str(row, "href"), 10, 500);
                var name = MoveRules.Between(Str(row, "name"), 1, 80);
                var kind = MoveRules.Code(MoveRules.Calendars, Str(row, "art"));
                if (href is null || name is null || kind is null)
                {
                    Report.Leave("calendars");
                    continue;
                }

                await Put("calendars", "insert into calendars (user_id, href, name, color, shown, kind) values (@P0, @P1, @P2, @P3, @P4, @P5)",
                    owner, href, name, MoveRules.Clip(Str(row, "farbe"), 9) ?? "", Bool(row, "an"), kind).ConfigureAwait(false);
            }

            // The vault moves byte for byte: the server never had the key, so the blocks stay readable with Peter's passphrase.
            foreach (var row in await ReadOld("select * from ablage where user_id = @P0", OldUser).ConfigureAwait(false))
            {
                await Put("vaults", """
                    insert into vaults (user_id, salt, iterations, pass_block, recovery_block, last_answered, created_at)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6)
                    """, owner, Str(row, "salz"), Int(row, "iterationen"), Str(row, "pass_block"), Str(row, "wieder_block"), Day(row, "zuletzt"), Time(row, "erstellt")).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select * from ablage_bloecke where user_id = @P0 order by erstellt", OldUser).ConfigureAwait(false))
            {
                await Put("vault_blocks", "insert into vault_blocks (id, user_id, block, changed_at) values (@P0, @P1, @P2, @P3)",
                    row["id"], owner, Str(row, "block"), Time(row, "geaendert")).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select * from rueckmeldungen where user_id = @P0 order by id", OldUser).ConfigureAwait(false))
            {
                var kind = MoveRules.Code(MoveRules.FeedbackKinds, Str(row, "art"));
                var weight = MoveRules.Code(MoveRules.FeedbackWeights, Str(row, "gewicht"));
                var area = MoveRules.Between(Str(row, "bereich"), 2, 30);
                if (kind is null || weight is null || area is null)
                {
                    Report.Leave("feedback");
                    continue;
                }

                await Put("feedback", "insert into feedback (user_id, kind, area, weight, text, status, created_at) values (@P0, @P1, @P2, @P3, @P4, @P5, @P6)",
                    owner, kind, area, weight, MoveRules.Clip(Str(row, "text"), 2000), MoveRules.Code(MoveRules.FeedbackStatus, Str(row, "status")) ?? "new",
                    Time(row, "created_at")).ConfigureAwait(false);
            }

            foreach (var row in await ReadOld("select ean, name, marke, kcal, protein, kh, fett, portion_g, updated_at from lebensmittel").ConfigureAwait(false))
            {
                var ean = Str(row, "ean") ?? "";
                var name = MoveRules.Between(Str(row, "name"), 1, 160);
                if (!System.Text.RegularExpressions.Regex.IsMatch(ean, @"^(\d{8}|\d{12,14})$") || name is null)
                {
                    Report.Leave("foods");
                    continue;
                }

                await Put("foods", """
                    insert into foods (user_id, ean, name, brand, kcal, protein, carbs, fat, portion_grams, updated_at)
                    values (@P0, @P1, @P2, @P3, @P4, @P5, @P6, @P7, @P8, @P9) on conflict do nothing
                    """, owner, ean, name, MoveRules.Clip(Str(row, "marke"), 80), Dec(row, "kcal"), Dec(row, "protein"), Dec(row, "kh"), Dec(row, "fett"),
                    Dec(row, "portion_g"), Time(row, "updated_at")).ConfigureAwait(false);
            }

            var stopwatchless = await ReadOld("select count(*) as n from zeit_kaufen where user_id = @P0", OldUser).ConfigureAwait(false);
            if (Long(stopwatchless[0], "n") is > 0 and var bought)
            {
                Report.Note("Ideen „Zeit kaufen“, die das neue Schema nicht kennt", (int)bought);
            }
        }

        private Task<List<Dictionary<string, object?>>> ReadOld(string sql, params object?[] values) => Read(old, oldTransaction, sql, cancellationToken, values);

        /// <summary>Writes one row. A row the new checks refuse is rolled back on its own and counted as left behind.</summary>
        private async Task<bool> Put(string table, string sql, params object?[] values)
        {
            await transaction.SaveAsync("row", cancellationToken).ConfigureAwait(false);
            try
            {
                await Execute(target, transaction, sql, cancellationToken, values).ConfigureAwait(false);
                await transaction.ReleaseAsync("row", cancellationToken).ConfigureAwait(false);
                Report.Take(table);
                return true;
            }
            catch (PostgresException)
            {
                await transaction.RollbackAsync("row", cancellationToken).ConfigureAwait(false);
                Report.Leave(table);
                return false;
            }
        }
    }

    private static DateTime EndOfDay(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(21, 0)), Berlin);

    private static int? Within(int? value, int min, int max) => value is { } v && v >= min && v <= max ? v : null;

    private static decimal? Within(decimal? value, decimal min, decimal max) => value is { } v && v >= min && v <= max ? v : null;

    private static JsonObject? ParseObject(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string? Str(Dictionary<string, object?> row, string column) => row.GetValueOrDefault(column) as string;

    private static int? Int(Dictionary<string, object?> row, string column) => row.GetValueOrDefault(column) switch
    {
        short s => s,
        int i => i,
        long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
        decimal d when d == decimal.Truncate(d) && d is >= int.MinValue and <= int.MaxValue => (int)d,
        _ => null,
    };

    private static long? Long(Dictionary<string, object?> row, string column) => row.GetValueOrDefault(column) switch
    {
        short s => s,
        int i => i,
        long l => l,
        _ => null,
    };

    private static decimal? Dec(Dictionary<string, object?> row, string column) => row.GetValueOrDefault(column) switch
    {
        decimal d => d,
        int i => i,
        short s => s,
        long l => l,
        double f => (decimal)f,
        _ => null,
    };

    private static bool Bool(Dictionary<string, object?> row, string column) => row.GetValueOrDefault(column) is true;

    private static DateOnly? Day(Dictionary<string, object?> row, string column) => row.GetValueOrDefault(column) switch
    {
        DateOnly d => d,
        DateTime t => DateOnly.FromDateTime(t),
        _ => null,
    };

    private static DateTime? Time(Dictionary<string, object?> row, string column) => row.GetValueOrDefault(column) is DateTime t ? DateTime.SpecifyKind(t.ToUniversalTime(), DateTimeKind.Utc) : null;

    private static JsonNode? Json(Dictionary<string, object?> row, string column)
    {
        try
        {
            return row.GetValueOrDefault(column) is string json ? JsonNode.Parse(json) : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static async Task<List<Dictionary<string, object?>>> Read(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params object?[] values)
    {
        await using var command = Command(connection, transaction, sql, values);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = await reader.IsDBNullAsync(i, cancellationToken).ConfigureAwait(false) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static async Task<object?> Scalar(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params object?[] values)
    {
        await using var command = Command(connection, transaction, sql, values);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is DBNull ? null : result;
    }

    private static async Task Execute(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params object?[] values)
    {
        await using var command = Command(connection, transaction, sql, values);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, object?[] values)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters.Add(values[i] is null ? new NpgsqlParameter("P" + i.ToString(CultureInfo.InvariantCulture), DBNull.Value) : new NpgsqlParameter("P" + i.ToString(CultureInfo.InvariantCulture), values[i]));
        }

        return command;
    }
}
