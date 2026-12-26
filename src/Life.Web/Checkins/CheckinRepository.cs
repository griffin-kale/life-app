using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Checkins;

public sealed record CheckinState(bool MorningDone, bool EveningDone, bool WeekDone, bool WeekStarted, bool WhoDue, int? LastWho);

public sealed record ProjectWeek(string Name, int Minutes, decimal HoursPerWeek);

public sealed record WeekReview(int Done, int FocusMinutes, IReadOnlyList<ProjectWeek> Projects);

/// <summary>Check-ins and the start of the week of one person. The answers stay in Life; nothing here goes to Claude.</summary>
public sealed class CheckinRepository(Database database, BerlinClock clock)
{
    /// <summary>Saves a check-in for today, the weekly one for the running week. A second one replaces the first; the evening routine's own two fields stay. False when a required answer is missing.</summary>
    public async Task<bool> SaveAsync(Guid userId, string? kind, IReadOnlyDictionary<string, IReadOnlyList<string>> form, CancellationToken cancellationToken = default)
    {
        var withWho = kind == "week" && (await StateAsync(userId, cancellationToken).ConfigureAwait(false)).WhoDue;
        if (CheckinRules.Check(kind, form, withWho) is not { } answers)
        {
            return false;
        }

        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into checkins (user_id, kind, day, answers) values (@UserId, @Kind, @Day, @Answers::jsonb)
            on conflict (user_id, kind, day) do update set created_at = now(),
              answers = excluded.answers || (select coalesce(jsonb_object_agg(key, value), '{}'::jsonb) from jsonb_each(checkins.answers) where key in ('made', 'closed'))
            """,
            new { UserId = userId, Kind = kind, Day = Date(CheckinRules.DayFor(kind!, clock.Today)), Answers = answers.ToJsonString() }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task<JsonObject?> FindAsync(Guid userId, string kind, DateOnly day, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var text = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
                "select answers::text from checkins where user_id = @UserId and kind = @Kind and day = @Day",
                new { UserId = userId, Kind = kind, Day = Date(day) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return text is null ? null : JsonNode.Parse(text) as JsonObject;
        }, cancellationToken);

    public Task<CheckinState> StateAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var today = clock.Today;
            var monday = CheckinRules.DayFor("week", today);
            var rows = (await connection.QueryAsync<(string Kind, DateTime Day)>(new CommandDefinition(
                "select kind, day from checkins where user_id = @UserId and day in (@Today, @Monday)",
                new { UserId = userId, Today = Date(today), Monday = Date(monday) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            var started = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "select exists (select 1 from week_starts where user_id = @UserId and monday = @Monday)",
                new { UserId = userId, Monday = Date(monday) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            // The newest weekly check-in that carries all five WHO-5 answers.
            var who = await connection.QueryFirstOrDefaultAsync<(DateTime Day, string Answers)?>(new CommandDefinition(
                "select day, answers::text from checkins where user_id = @UserId and kind = 'week' and answers ?& array['who1', 'who2', 'who3', 'who4', 'who5'] order by day desc limit 1",
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            bool Has(string kind, DateOnly day) => rows.Any(r => r.Kind == kind && DateOnly.FromDateTime(r.Day) == day);
            return new CheckinState(Has("morning", today), Has("evening", today), Has("week", monday), started,
                CheckinRules.WhoDue(who is { } last ? DateOnly.FromDateTime(last.Day) : null, monday),
                who is { } found ? CheckinRules.Who5(JsonNode.Parse(found.Answers) as JsonObject) : null);
        }, cancellationToken);

    /// <summary>Last week in numbers: tasks done, focus time, and per active project the time against its hours per week.</summary>
    public Task<WeekReview> ReviewAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var to = clock.WeekStart.ToUniversalTime();
            var range = new { UserId = userId, From = to.AddDays(-7), To = to };
            var done = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "select count(*)::int from items where user_id = @UserId and status = 'done' and done_at >= @From and done_at < @To", range, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var focus = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "select coalesce(sum(minutes), 0)::int from focus_blocks where user_id = @UserId and started_at >= @From and started_at < @To", range, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var projects = await connection.QueryAsync<(string Name, int Minutes, decimal HoursPerWeek)>(new CommandDefinition(
                """
                select p.name, coalesce(sum(f.minutes), 0)::int, p.hours_per_week
                from projects p left join focus_blocks f on f.project_id = p.id and f.started_at >= @From and f.started_at < @To
                where p.user_id = @UserId and p.status = 'active'
                group by p.id order by p.created_at
                """, range, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return new WeekReview(done, focus, [.. projects.Select(p => new ProjectWeek(p.Name, p.Minutes, p.HoursPerWeek))]);
        }, cancellationToken);

    public Task<int> StartWeekAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into week_starts (user_id, monday) values (@UserId, @Monday) on conflict do nothing",
            new { UserId = userId, Monday = Date(CheckinRules.DayFor("week", clock.Today)) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);
}
