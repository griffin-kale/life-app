using Dapper;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Core;

/// <summary>An entry of the Ponyhof list in the person's own words.</summary>
public sealed record SomedayItem(Guid Id, string Text);

/// <summary>One of the three things of a week.</summary>
public sealed record WeekThing(Guid Id, string Text, bool Done, bool OnToday);

public sealed class SundayHour
{
    public int Step { get; set; } = 1;

    public string? Neglected { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }
}

public sealed record WeekLook(int Done, int SportDays, int Evenings, IReadOnlyList<(DateOnly Day, string Text)> Made);

/// <summary>The Ponyhof list, the three things of a week and the hour on Sunday. Nothing here goes to Claude.</summary>
public sealed class SundayRepository(Database database, BerlinClock clock)
{
    public const int MaxListed = 200;

    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    /// <summary>
    /// Everything open that is neither on Today nor one of the running or the coming week's things, newest first,
    /// whatever pile an earlier sort run put it on. So nothing captured can go missing.
    /// </summary>
    public Task<IReadOnlyList<SomedayItem>> SomedayAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync<IReadOnlyList<SomedayItem>>(userId, async (connection, transaction) =>
            (await connection.QueryAsync<SomedayItem>(new CommandDefinition(
                """
                select id, left(coalesce(case when title_locked then title end, text), 300) as text from items
                where user_id = @UserId and status in ('new', 'sorted') and not on_today and (week_of is null or week_of < @Monday)
                order by created_at desc limit @Max
                """,
                new { UserId = userId, Monday = Date(CoreRules.Monday(clock.Today)), Max = MaxListed }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList(), cancellationToken);

    public Task<IReadOnlyList<WeekThing>> ThingsAsync(Guid userId, DateOnly monday, CancellationToken cancellationToken = default)
        => database.AsUserAsync<IReadOnlyList<WeekThing>>(userId, async (connection, transaction) =>
            (await connection.QueryAsync<WeekThing>(new CommandDefinition(
                """
                select id, left(coalesce(case when title_locked then title end, text), 300) as text, status = 'done' as done, on_today as OnToday from items
                where user_id = @UserId and week_of = @Monday and status in ('new', 'sorted', 'done')
                order by created_at
                """,
                new { UserId = userId, Monday = Date(monday) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList(), cancellationToken);

    /// <summary>From the list into the week. False when the week has its three already.</summary>
    public Task<bool> IntoWeekAsync(Guid userId, Guid itemId, DateOnly monday, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            await Places.LockAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false);
            return await Places.WeekHasRoomAsync(connection, transaction, userId, monday, cancellationToken).ConfigureAwait(false)
                && await connection.ExecuteAsync(new CommandDefinition(
                    "update items set week_of = @Monday, updated_at = now() where id = @ItemId and user_id = @UserId and status in ('new', 'sorted') and week_of is distinct from @Monday",
                    new { UserId = userId, ItemId = itemId, Monday = Date(monday) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
        }, cancellationToken);

    /// <summary>Out of the week, back onto the list. A finished thing stays where it was done.</summary>
    public Task<int> OutOfWeekAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update items set week_of = null, updated_at = now() where id = @ItemId and user_id = @UserId and status in ('new', 'sorted')",
            new { UserId = userId, ItemId = itemId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    // ---------- The hour ----------

    public Task<SundayHour?> HourAsync(Guid userId, DateOnly monday, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<SundayHour>(new CommandDefinition(
            "select step::int as Step, neglected as Neglected, started_at as StartedAt, finished_at as FinishedAt from sunday_hours where user_id = @UserId and monday = @Monday",
            new { UserId = userId, Monday = Date(monday) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Starts the hour. A running one goes on, a finished one starts again.</summary>
    public Task<int> StartAsync(Guid userId, DateOnly monday, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into sunday_hours (user_id, monday, started_at) values (@UserId, @Monday, @Now)
            on conflict (user_id, monday) do update set step = 1, started_at = excluded.started_at, finished_at = null
            where sunday_hours.finished_at is not null
            """,
            new { UserId = userId, Monday = Date(monday), Now = clock.UtcNow.ToUniversalTime() }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>One step on from the step the page showed. A form sent twice does not skip a step; after the last one the hour is over.</summary>
    public Task<int> NextAsync(Guid userId, DateOnly monday, int from, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            update sunday_hours set step = least(step + 1, @Last), finished_at = case when step = @Last then @Now end
            where user_id = @UserId and monday = @Monday and step = @From and finished_at is null
            """,
            new { UserId = userId, Monday = Date(monday), From = from, Last = CoreRules.SundaySteps, Now = clock.UtcNow.ToUniversalTime() }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public Task<int> BackAsync(Guid userId, DateOnly monday, int from, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update sunday_hours set step = step - 1 where user_id = @UserId and monday = @Monday and step = @From and step > 1 and finished_at is null",
            new { UserId = userId, Monday = Date(monday), From = from }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>The one answer about the five types of wealth. False for an unknown area.</summary>
    public async Task<bool> SaveNeglectedAsync(Guid userId, DateOnly monday, string? area, CancellationToken cancellationToken = default)
        => CoreRules.Wealth.Any(w => w.Code == area) && await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update sunday_hours set neglected = @Area where user_id = @UserId and monday = @Monday and finished_at is null",
            new { UserId = userId, Monday = Date(monday), Area = area }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    /// <summary>The week from this Monday on in a few numbers, plus what the person wrote in the evenings.</summary>
    public Task<WeekLook> LookAsync(Guid userId, DateOnly monday, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            CommandDefinition Query(string sql) => new(sql, new { UserId = userId, From = Date(monday), To = Date(monday.AddDays(7)) }, transaction, cancellationToken: cancellationToken);
            var done = await connection.ExecuteScalarAsync<int>(Query("select count(*)::int from items where user_id = @UserId and status = 'done' and (done_at at time zone 'Europe/Berlin') >= @From and (done_at at time zone 'Europe/Berlin') < @To")).ConfigureAwait(false);
            var sport = await connection.ExecuteScalarAsync<int>(Query("select count(distinct day)::int from workouts where user_id = @UserId and source = 'life' and day >= @From and day < @To")).ConfigureAwait(false);
            var evenings = (await connection.QueryAsync<(DateTime Day, bool Closed, string? Made)>(Query(
                "select day, coalesce(answers -> 'closed' = 'true'::jsonb, false), answers ->> 'made' from checkins where user_id = @UserId and kind = 'evening' and day >= @From and day < @To order by day")).ConfigureAwait(false)).ToList();
            return new WeekLook(done, sport, evenings.Count(e => e.Closed), [.. evenings.Where(e => e.Made is not null).Select(e => (DateOnly.FromDateTime(e.Day), e.Made!))]);
        }, cancellationToken);
}
