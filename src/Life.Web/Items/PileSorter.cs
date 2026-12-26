using System.Globalization;
using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Claude;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Items;

public sealed class PileItem
{
    public Guid Id { get; set; }

    public string Label { get; set; } = "";

    public string Pile { get; set; } = "";

    public string? Reason { get; set; }
}

public enum SortMode
{
    /// <summary>First look of the day: think the suggestions for today anew.</summary>
    Day,

    /// <summary>Something new came in while the person works: keep the suggestions stable.</summary>
    Addendum,
}

/// <summary>
/// The sort run. Claude puts open items on piles and suggests at most three for today.
/// Today's own list belongs to the person: the run never moves, ranks or merges what stands there.
/// </summary>
public sealed class PileSorter(Database database, ClaudeClient claude, Life.Web.Compass.CompassRepository compass, BerlinClock clock, TimeProvider time)
{
    public const int MaxSuggestions = 3;

    public static readonly IReadOnlyList<string> Piles = ["now", "week", "delegate", "parked", "drop"];

    private static readonly Dictionary<string, string> PileWords = new(StringComparer.Ordinal)
    {
        ["now"] = "nach Jetzt geholt", ["week"] = "in die Woche geschoben", ["delegate"] = "zum Delegieren gelegt",
        ["parked"] = "geparkt", ["drop"] = "zum Streichen gelegt", ["archived"] = "gestrichen",
    };

    /// <summary>Asks for a run. With "Ruhig" on there is none: the person sorts in the hour on Sunday, and a run could merge entries away. A day run is asked for at most once per day, on the first look at Today.</summary>
    public Task RequestAsync(Guid userId, SortMode mode, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            mode == SortMode.Day
                ? """
                  insert into sort_runs (user_id, requested, day) select @UserId, 'day', @Today where not exists (select 1 from users where id = @UserId and quiet)
                  on conflict (user_id) do update set requested = 'day', day = @Today
                  where sort_runs.day is distinct from @Today
                  """
                : """
                  insert into sort_runs (user_id, requested) select @UserId, 'addendum' where not exists (select 1 from users where id = @UserId and quiet)
                  on conflict (user_id) do update set requested = coalesce(sort_runs.requested, 'addendum')
                  """,
            new { UserId = userId, Today = clock.Today.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>The person asks for a fresh run by hand, also a second time on the same day.</summary>
    public Task AskAgainAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into sort_runs (user_id, requested, day) values (@UserId, 'day', @Today)
            on conflict (user_id) do update set requested = 'day', day = @Today
            """,
            new { UserId = userId, Today = clock.Today.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>What the Plan page shows: everything on a pile that is not on the person's own list for today.</summary>
    public async Task<(IReadOnlyList<PileItem> Items, string? Error, bool Running)> PlanAsync(Guid userId, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var rows = (await connection.QueryAsync<PileItem>(new CommandDefinition(
                """
                select id as Id, coalesce(case when title_locked then title end, next_step, title, text) as Label, pile as Pile, pile_reason as Reason
                from items
                where user_id = @UserId and status = 'sorted' and merged_into is null and not on_today and pile is not null
                order by pile_rank nulls last, created_at limit 300
                """,
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
            var run = await connection.QuerySingleOrDefaultAsync<(string? Requested, string? Error)>(new CommandDefinition(
                "select requested, error from sort_runs where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return ((IReadOnlyList<PileItem>)rows, run.Error, run.Requested is not null);
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>People whose run is asked for. Read in the sorter's own narrow context.</summary>
    public async Task<IReadOnlyList<Guid>> WaitingAsync(CancellationToken cancellationToken = default)
        => [.. await database.InContextAsync([(DbContextKey.Worker, "sorter")], (connection, transaction) => connection.QueryAsync<Guid>(new CommandDefinition(
            "select user_id from sort_runs where requested is not null limit 20", transaction: transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];

    /// <summary>Runs what was asked for. Errors stay with the run as our own sentence.</summary>
    public async Task RunRequestedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var requested = await database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
            "update sort_runs set requested = null where user_id = @UserId and requested is not null returning (select requested from sort_runs where user_id = @UserId)",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        if (requested is null)
        {
            return;
        }

        string? error = null;
        try
        {
            await RunAsync(userId, requested == "day" ? SortMode.Day : SortMode.Addendum, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is ClaudeUnavailableException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            error = failure is ClaudeUnavailableException ? failure.Message : "Sortieren hat nicht geklappt. Versuch es später noch einmal.";
        }

        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update sort_runs set ran_at = now(), error = @Error where user_id = @UserId", new { UserId = userId, Error = error }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
    }

    public async Task RunAsync(Guid userId, SortMode mode, CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        var todayDate = today.ToDateTime(TimeOnly.MinValue);
        var (items, corrections, projects) = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var open = (await connection.QueryAsync<OpenItem>(new CommandDefinition(
                """
                select id as Id, text as Text, title as Title, title_locked as TitleLocked, next_step as NextStep, category as Category,
                  leverage as Leverage, effort_minutes as EffortMinutes, due_on as DueOn, owner as Owner, delegate_to as DelegateTo,
                  pile as Pile, pile_rank as PileRank, pile_reason as PileReason, on_today as OnToday, today_rank as TodayRank,
                  manual_day as ManualDay, manual_pile as ManualPile, created_at as CreatedAt,
                  (select p.name from projects p where p.id = items.project_id and p.status = 'active') as ProjectName
                from items
                where user_id = @UserId and status = 'sorted' and merged_into is null
                  -- Tasks of parked, handed over or finished projects do not show up in the run.
                  and (project_id is null or project_id in (select id from projects where user_id = @UserId and status = 'active'))
                  and (category in ('bottleneck', 'decision', 'task', 'project', 'private') or (category = 'idea' and parked_until < now()))
                order by created_at desc limit 80
                """,
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
            var recent = (await connection.QueryAsync<(string? FromPile, string ToPile, string Label)>(new CommandDefinition(
                """
                select c.from_pile, c.to_pile, coalesce(case when i.title_locked then i.title end, i.next_step, i.title, i.text)
                from corrections c join items i on i.id = c.item_id
                where c.user_id = @UserId order by c.created_at desc limit 20
                """,
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
            var active = (await connection.QueryAsync<(string Name, decimal Hours, string NextStep, int Minutes)>(new CommandDefinition(
                """
                select p.name, p.hours_per_week, p.next_step,
                  coalesce((select sum(greatest(0, extract(epoch from (coalesce(f.ended_at, f.paused_at, @Now) - f.started_at)) - f.pause_seconds) / 60)
                    from focus_blocks f where f.user_id = @UserId and f.project_id = p.id and f.started_at >= @WeekStart), 0)::int
                from projects p where p.user_id = @UserId and p.status = 'active' order by p.created_at
                """,
                new { UserId = userId, Now = time.GetUtcNow(), WeekStart = clock.WeekStart.ToUniversalTime() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
            return (open, recent, active);
        }, cancellationToken).ConfigureAwait(false);
        if (items.Count == 0)
        {
            return;
        }

        var context = await compass.ContextLinesAsync(userId, cancellationToken).ConfigureAwait(false);
        var answer = await claude.AskJsonAsync(userId, Prompt(items, corrections, projects, context, mode, today), ClaudeModel.Standard, 4000, cancellationToken).ConfigureAwait(false);

        // Claude's answer is unsafe input: only known numbers and known piles count.
        var plan = new Dictionary<int, (string Pile, int Rank, string? Reason)>();
        foreach (var entry in (answer["list"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var n = Number(entry, "n");
            var pile = entry["pile"] is JsonValue p && p.TryGetValue<string>(out var text) ? text : null;
            if (n is null || n < 0 || n >= items.Count || pile is null || !Piles.Contains(pile))
            {
                continue;
            }

            var reason = entry["reason"] is JsonValue r && r.TryGetValue<string>(out var why) ? why.Trim() : "";
            plan[n.Value] = (pile, Number(entry, "rank") is > 0 and var rank ? rank : 99, reason.Length == 0 ? null : reason[..Math.Min(160, reason.Length)]);
        }

        for (var n = 0; n < items.Count; n++)
        {
            var item = items[n];
            var reason = plan.TryGetValue(n, out var planned) ? planned.Reason : item.PileReason;
            if (item.OnToday)
            {
                // Today belongs to the person: it stays there, in their own order.
                plan[n] = ("now", item.TodayRank ?? 99, reason);
            }
            else if (item.ManualDay == todayDate && item.ManualPile is not null)
            {
                // What the person decided today holds, whatever Claude thinks.
                plan[n] = (item.ManualPile, plan.TryGetValue(n, out var p) ? p.Rank : 99, reason);
            }
        }

        // Claude's own choice for today is only a suggestion: at most three, the person's list does not count.
        var suggestions = plan.Where(e => e.Value.Pile == "now" && !items[e.Key].OnToday)
            .OrderByDescending(e => items[e.Key].ManualDay == todayDate).ThenBy(e => e.Value.Rank).Select(e => e.Key).ToList();
        foreach (var n in suggestions.Skip(MaxSuggestions))
        {
            plan[n] = ("week", 0, plan[n].Reason);
        }

        var merged = new Dictionary<int, int>();
        foreach (var entry in (answer["duplicates"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var keep = Number(entry, "keep");
            if (keep is null || keep < 0 || keep >= items.Count)
            {
                continue;
            }

            foreach (var node in entry["drop"] as JsonArray ?? [])
            {
                var drop = node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number && int.TryParse(v.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : -1;
                if (drop >= 0 && drop < items.Count && drop != keep && !items[drop].OnToday && items[drop].ManualDay != todayDate)
                {
                    merged[drop] = keep.Value;
                }
            }
        }

        await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            foreach (var (n, target) in plan)
            {
                if (merged.ContainsKey(n))
                {
                    continue;
                }

                // The condition also protects items the person put on Today while the run was thinking.
                await connection.ExecuteAsync(new CommandDefinition(
                    """
                    update items set pile_reason = @Reason, piled_at = now(),
                      pile = case when on_today then pile else @Pile end,
                      pile_rank = case when on_today then pile_rank else @Rank end
                    where id = @ItemId and user_id = @UserId and status = 'sorted'
                    """,
                    new { UserId = userId, ItemId = items[n].Id, target.Pile, target.Rank, target.Reason }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            foreach (var (drop, keep) in merged)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "update items set merged_into = @Keep, status = 'archived', pile = null, updated_at = now() where id = @ItemId and user_id = @UserId and not on_today and status = 'sorted'",
                    new { UserId = userId, ItemId = items[drop].Id, Keep = items[keep].Id }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The prompt names only the weekday. Deadlines are relative, ages are days.</summary>
    private string Prompt(List<OpenItem> items, List<(string? FromPile, string ToPile, string Label)> corrections, List<(string Name, decimal Hours, string NextStep, int Minutes)> projects, IReadOnlyList<string> context, SortMode mode, DateOnly today)
    {
        var lines = items.Select((item, n) =>
        {
            var manual = item.OnToday
                ? " | STEHT AUF DER HEUTE-LISTE DES MENSCHEN: now (nicht ändern)"
                : item.ManualDay == today.ToDateTime(TimeOnly.MinValue) ? $" | HEUTE VOM MENSCHEN GESETZT: {item.ManualPile} (nicht ändern)" : "";
            var who = item.Owner == "delegate" ? "delegieren" + (item.DelegateTo is null ? "" : " an " + item.DelegateTo) : "selbst";
            var age = Math.Max(0, today.DayNumber - DateOnly.FromDateTime(item.CreatedAt).DayNumber);
            return string.Create(CultureInfo.InvariantCulture,
                $"{n}. {Cut(item.Label, 120)} | Eintrag: {Cut(item.Text, 220).Replace('\n', ' ')} | Kategorie: {item.Category} | Projekt: {item.ProjectName ?? "keins (Nebenbei)"} | Hebel: {item.Leverage?.ToString(CultureInfo.InvariantCulture) ?? "-"} | Aufwand: {Effort(item.EffortMinutes)} | Frist: {clock.Relative(item.DueOn is { } due ? DateOnly.FromDateTime(due) : null)} | Wer: {who} | Bisher: {item.Pile ?? "neu"} | Alter: {age} Tage{manual}");
        });

        var parts = new List<string>
        {
            "SORTIERLAUF",
            "Du bist Stabschef eines Menschen. Du sortierst seine offenen Einträge so, dass er heute an den richtigen drei Dingen arbeitet. Deutsch, knapp, keine Floskeln.",
            "Heute ist " + today.ToString("dddd", CultureInfo.GetCultureInfo("de-DE")) + ".",
            string.Join("\n",
                "Regeln:",
                "1. Engpass zuerst. Was den Engpass verkleinert, kommt vor allem anderen. Aufgaben aktiver Projekte kommen vor Aufgaben ohne Projekt; „Nebenbei“ füllt \"now\" nur, wenn für die Projekte nichts Sinnvolles offen ist. Hebel 3 heißt: wirkt direkt auf den Engpass.",
                $"2. \"now\": höchstens {MaxSuggestions} Einträge für heute. Bevorzuge Frist heute oder morgen, hohen Hebel und Schritte, die andere freischalten. Höchstens ein halber Tag unter den dreien. Am Wochenende nur, was wirklich heute sein muss, gern Privates.",
                "3. \"week\": sinnvoll in dieser Woche. \"delegate\": jemand anderes kann es gut. \"parked\": nicht diese Woche, aber behalten. \"drop\": zahlt auf kein Ziel ein, ist veraltet oder doppelt erledigt. Streichen sparsam vorschlagen.",
                "4. Was der Mensch heute selbst gesetzt hat, bleibt genau dort.",
                mode == SortMode.Addendum
                    ? "5. Nachtrag: Der Mensch arbeitet gerade. Lass die bisherige now-Liste stehen. Tausche nur, wenn ein neuer Eintrag klar dringender ist (Frist heute oder Hebel 3 und klein)."
                    : "5. Neuer Tag: Denk die now-Liste neu. Was gestern liegen blieb, prüfst du ehrlich: noch wichtig oder in die Woche.",
                "6. Gleiche Sache doppelt festgehalten: in \"duplicates\" zusammenführen, den klareren Eintrag behalten.",
                "7. \"reason\": höchstens 10 Wörter, konkret mit Hebel, Frist oder Aufwand. Kein Lob, keine Floskel.",
                "8. Rang 1 in \"now\" ist die eine Sache des Tages: die eine Sache, durch die alles andere leichter oder unnötig wird."),
        };
        parts.Insert(3, "Was gerade zählt (vom Menschen selbst):\n" + (context.Count > 0 ? string.Join("\n", context) : "nicht angegeben"));
        if (projects.Count > 0)
        {
            parts.Insert(4, "Aktive Projekte des Menschen (höchstens drei, Ziel in Stunden pro Woche; was darauf einzahlt, kommt vor allem anderen):\n" + string.Join("\n", projects.Select(p =>
                string.Create(CultureInfo.InvariantCulture, $"- {p.Name}: {Math.Round(p.Minutes / 6.0) / 10} von {p.Hours} Stunden diese Woche{(p.NextStep.Length > 0 ? $" | nächster Schritt: {p.NextStep}" : "")}"))));
        }

        if (corrections.Count > 0)
        {
            parts.Add("So hat der Mensch zuletzt korrigiert. Lerne daraus, was ihm wichtiger ist als dir:\n" + string.Join("\n", corrections.Select(c =>
                $"- „{Cut(c.Label, 90)}“ {PileWords.GetValueOrDefault(c.ToPile, c.ToPile)}{(c.FromPile is null ? "" : $" (war: {c.FromPile})")}")));
        }

        parts.Add("Offene Einträge:\n" + string.Join("\n", lines));
        parts.Add("Antworte nur mit JSON: {\"list\": [{\"n\": Nummer, \"pile\": \"now\"|\"week\"|\"delegate\"|\"parked\"|\"drop\", \"rank\": 1 bis N innerhalb des Stapels, \"reason\": string}], \"duplicates\": [{\"keep\": Nummer, \"drop\": [Nummern]}]}. Jeder Eintrag kommt genau einmal in \"list\" vor.");
        return string.Join("\n\n", parts);
    }

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;

    private static string Effort(int? minutes) => minutes switch { null or 0 => "-", <= 20 => "15 Min", <= 90 => "1 Std", _ => "halber Tag" };

    private static int? Number(JsonObject source, string key)
        => source[key] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number
            && double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number is >= int.MinValue and <= int.MaxValue
            ? (int)Math.Round(number)
            : null;

    private sealed class OpenItem
    {
        public Guid Id { get; set; }

        public string Text { get; set; } = "";

        public string? Title { get; set; }

        public bool TitleLocked { get; set; }

        public string? NextStep { get; set; }

        public string? Category { get; set; }

        public short? Leverage { get; set; }

        public int? EffortMinutes { get; set; }

        public DateTime? DueOn { get; set; }

        public string Owner { get; set; } = "me";

        public string? DelegateTo { get; set; }

        public string? Pile { get; set; }

        public int? PileRank { get; set; }

        public string? PileReason { get; set; }

        public bool OnToday { get; set; }

        public int? TodayRank { get; set; }

        public DateTime? ManualDay { get; set; }

        public string? ManualPile { get; set; }

        public DateTime CreatedAt { get; set; }

        public string? ProjectName { get; set; }

        public string Label => (TitleLocked ? Title : null) ?? NextStep ?? Title ?? Text;
    }
}
