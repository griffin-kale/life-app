using Dapper;
using Life.Web.Core;

namespace Life.Web.Data;

public sealed record TodayItem(Guid Id, string Text);

/// <summary>Today belongs to the person: their own list in their own order, plus what they finished today.</summary>
public sealed class TodayRepository(Database database, Life.Web.Security.BerlinClock clock)
{
    public const int MaxTextLength = 8000;

    public Task<IReadOnlyList<TodayItem>> OpenAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync<IReadOnlyList<TodayItem>>(userId, async (connection, transaction) =>
            (await connection.QueryAsync<TodayItem>(new CommandDefinition(
                """
                select id, coalesce(case when title_locked then title end, next_step, title, text) as text from items
                where user_id = @UserId and on_today and status in ('new', 'sorted')
                order by today_rank nulls last, created_at
                limit 200
                """,
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList(), cancellationToken);

    public Task<IReadOnlyList<TodayItem>> DoneSinceAsync(Guid userId, DateTimeOffset dayStart, CancellationToken cancellationToken = default)
        => database.AsUserAsync<IReadOnlyList<TodayItem>>(userId, async (connection, transaction) =>
            (await connection.QueryAsync<TodayItem>(new CommandDefinition(
                """
                select id, coalesce(case when title_locked then title end, next_step, title, text) as text from items
                where user_id = @UserId and status = 'done' and done_at >= @DayStart
                order by done_at desc
                limit 200
                """,
                new { UserId = userId, DayStart = dayStart.ToUniversalTime() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList(), cancellationToken);

    /// <summary>Captures a thought and puts it at the end of today's list. False for empty or oversized text and when three things are open already.</summary>
    public Task<bool> AddAsync(Guid userId, string? text, CancellationToken cancellationToken = default)
        => InsertAsync(userId, text, true, "now", null, cancellationToken);

    /// <summary>Captures onto the Ponyhof list. There is always room.</summary>
    public Task<bool> AddSomedayAsync(Guid userId, string? text, CancellationToken cancellationToken = default)
        => InsertAsync(userId, text, false, "parked", null, cancellationToken);

    /// <summary>One of the three things of the week that starts on this Monday. False when the week has three.</summary>
    public Task<bool> AddToWeekAsync(Guid userId, string? text, DateOnly monday, CancellationToken cancellationToken = default)
        => InsertAsync(userId, text, false, "week", monday, cancellationToken);

    private async Task<bool> InsertAsync(Guid userId, string? text, bool onToday, string pile, DateOnly? monday, CancellationToken cancellationToken)
    {
        var clean = text?.Trim();
        if (string.IsNullOrEmpty(clean) || clean.Length > MaxTextLength)
        {
            return false;
        }

        return await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            await Places.LockAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false);
            if ((onToday && !await Places.TodayHasRoomAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false))
                || (monday is { } week && !await Places.WeekHasRoomAsync(connection, transaction, userId, week, cancellationToken).ConfigureAwait(false)))
            {
                return false;
            }

            var id = await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
                """
                insert into items (user_id, text, on_today, pile, category, week_of, today_rank)
                values (@UserId, @Text, @OnToday, @Pile, case when @Pile = 'parked' then null else 'task' end, @Monday,
                  case when @OnToday then (select coalesce(max(today_rank), 0) + 1 from items where user_id = @UserId and on_today) end)
                returning id
                """,
                new { UserId = userId, Text = clean, OnToday = onToday, Pile = pile, Monday = monday?.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

            // A known person named in the entry counts as a contact. This runs in Life, without Claude.
            await Life.Web.People.PeopleRepository.RecordMentionsAsync(connection, transaction, userId, id, clean, clock.Today, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> MarkDoneAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            with done as (
              update items set status = 'done', done_at = now(), on_today = false, today_rank = null
              where id = @ItemId and user_id = @UserId and status in ('new', 'sorted')
              returning project_id
            ), moved as (
              update projects set moved_at = now() where user_id = @UserId and id in (select project_id from done)
            )
            select count(*)::int from done
            """,
            new { UserId = userId, ItemId = itemId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;
}
