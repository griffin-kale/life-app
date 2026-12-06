using Dapper;
using Life.Web.Data;

namespace Life.Web.Projects;

public sealed class FocusBlock
{
    public Guid Id { get; set; }

    public Guid? ItemId { get; set; }

    public Guid? ProjectId { get; set; }

    public string Title { get; set; } = "";

    public string? ProjectName { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime? PausedAt { get; set; }

    public int PauseSeconds { get; set; }

    public bool Paused => PausedAt is not null;

    public double SecondsAt(DateTimeOffset now)
        => ProjectRules.StopwatchSeconds(new DateTimeOffset(StartedAt, TimeSpan.Zero), PauseSeconds, PausedAt is { } paused ? new DateTimeOffset(paused, TimeSpan.Zero) : null, now);
}

/// <summary>
/// The stopwatch: one running block per person, no fixed end, pauses do not count.
/// The time counts for the task's project. It keeps running while the app is closed, because only the start is stored.
/// </summary>
public sealed class FocusRepository(Database database, TimeProvider time)
{
    /// <summary>A stopwatch older than this was forgotten. It is closed at its last sensible moment instead of counting on.</summary>
    public static readonly TimeSpan MaxRun = TimeSpan.FromHours(16);

    public Task<FocusBlock?> RunningAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<FocusBlock>(new CommandDefinition(
            """
            select f.id as Id, f.item_id as ItemId, f.project_id as ProjectId, f.title as Title, p.name as ProjectName,
              f.started_at as StartedAt, f.paused_at as PausedAt, f.pause_seconds as PauseSeconds
            from focus_blocks f left join projects p on p.id = f.project_id
            where f.user_id = @UserId and f.ended_at is null
            """,
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Starts the stopwatch for a task. False when one already runs or the task is not the person's.</summary>
    public Task<bool> StartAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var now = time.GetUtcNow();
            // A forgotten stopwatch ends itself, so it never blocks a new start.
            await connection.ExecuteAsync(new CommandDefinition(
                """
                update focus_blocks set ended_at = coalesce(paused_at, started_at + @MaxRun), paused_at = null,
                  minutes = greatest(0, round((extract(epoch from (coalesce(paused_at, started_at + @MaxRun) - started_at)) - pause_seconds) / 60))::int
                where user_id = @UserId and ended_at is null and started_at < @Now - @MaxRun
                """,
                new { UserId = userId, Now = now, MaxRun }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

            return await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into focus_blocks (user_id, item_id, project_id, title, started_at)
                select @UserId, i.id, i.project_id, left(coalesce(case when i.title_locked then i.title end, i.next_step, i.title, i.text), 120), @Now
                from items i
                where i.id = @ItemId and i.user_id = @UserId and i.status in ('new', 'sorted')
                  and not exists (select 1 from focus_blocks where user_id = @UserId and ended_at is null)
                """,
                new { UserId = userId, ItemId = itemId, Now = now }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
        }, cancellationToken);

    /// <summary>Pause or go on. Paused time does not count.</summary>
    public Task<bool> PauseAsync(Guid userId, bool pause, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) => await connection.ExecuteAsync(new CommandDefinition(
            pause
                ? "update focus_blocks set paused_at = @Now where user_id = @UserId and ended_at is null and paused_at is null"
                : "update focus_blocks set pause_seconds = pause_seconds + greatest(0, extract(epoch from (@Now - paused_at)))::int, paused_at = null where user_id = @UserId and ended_at is null and paused_at is not null",
            new { UserId = userId, Now = time.GetUtcNow() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1, cancellationToken);

    /// <summary>Stops the stopwatch and writes down the real minutes. With <paramref name="markDone"/> the task is signed off too.</summary>
    public Task<int?> StopAsync(Guid userId, bool markDone = false, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var now = time.GetUtcNow();
            var stopped = await connection.QuerySingleOrDefaultAsync<(int Minutes, Guid? ItemId, Guid? ProjectId)?>(new CommandDefinition(
                """
                update focus_blocks set ended_at = coalesce(paused_at, @Now), paused_at = null,
                  minutes = greatest(0, round((extract(epoch from (coalesce(paused_at, @Now) - started_at)) - pause_seconds) / 60))::int
                where user_id = @UserId and ended_at is null
                returning minutes, item_id, project_id
                """,
                new { UserId = userId, Now = now }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (stopped is not { } block)
            {
                return (int?)null;
            }

            await ProjectRepository.TouchAsync(connection, transaction, userId, block.ProjectId, now, cancellationToken).ConfigureAwait(false);
            if (markDone && block.ItemId is not null)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "update items set status = 'done', done_at = @Now, on_today = false, today_rank = null where id = @ItemId and user_id = @UserId and status in ('new', 'sorted')",
                    new { UserId = userId, block.ItemId, Now = now }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return block.Minutes;
        }, cancellationToken);
}
