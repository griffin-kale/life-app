using Dapper;
using Life.Web.Data;
using Npgsql;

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

    public string Kind { get; set; } = "stopwatch";

    public int? PlannedMinutes { get; set; }

    public int? BreakMinutes { get; set; }

    public string? Music { get; set; }

    public bool MusicTest { get; set; }

    public string? StandardName { get; set; }

    public bool IsBlock => Kind == "block";

    public bool Paused => PausedAt is not null;

    public (BlockPhase Phase, int RemainingSeconds) PhaseAt(DateTimeOffset now)
        => BlockRules.Phase(new DateTimeOffset(StartedAt, TimeSpan.Zero), PlannedMinutes ?? 0, BreakMinutes ?? 0, now);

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
              f.started_at as StartedAt, f.paused_at as PausedAt, f.pause_seconds as PauseSeconds,
              f.kind as Kind, f.planned_minutes as PlannedMinutes, f.break_minutes as BreakMinutes, f.music as Music, f.music_test as MusicTest, s.name as StandardName
            from focus_blocks f left join projects p on p.id = f.project_id left join challenge_standards s on s.id = f.standard_id
            where f.user_id = @UserId and f.ended_at is null
            """,
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Starts the stopwatch for a task. False when one already runs or the task is not the person's.</summary>
    public Task<bool> StartAsync(Guid userId, Guid itemId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var now = time.GetUtcNow();
            await CloseForgottenAsync(connection, transaction, userId, now, cancellationToken).ConfigureAwait(false);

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

    /// <summary>
    /// Starts a fixed block, for a task, a focus standard of the running challenge or on its own. In a running music test Life picks the music,
    /// so the comparison stays fair. Returns a sentence for the person when it does not start.
    /// </summary>
    public Task<string?> StartBlockAsync(Guid userId, Guid? itemId, Guid? standardId, int focus, int pause, string? music, DateOnly today, CancellationToken cancellationToken = default)
    {
        if (!BlockRules.LengthOk(focus, pause))
        {
            return Task.FromResult<string?>("Diese Länge gibt es nicht.");
        }

        if (music != "test" && BlockRules.Music.All(m => m.Code != music))
        {
            return Task.FromResult<string?>("Diese Musik gibt es nicht.");
        }

        return database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var now = time.GetUtcNow();
            await CloseForgottenAsync(connection, transaction, userId, now, cancellationToken).ConfigureAwait(false);
            if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "select exists (select 1 from focus_blocks where user_id = @UserId and ended_at is null)", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false))
            {
                return "Es läuft schon ein Fokus.";
            }

            (string Title, Guid? ProjectId)? item = null;
            if (itemId is { } id)
            {
                item = await connection.QuerySingleOrDefaultAsync<(string, Guid?)?>(new CommandDefinition(
                    """
                    select left(coalesce(case when title_locked then title end, next_step, title, text), 120), project_id
                    from items where id = @ItemId and user_id = @UserId and status in ('new', 'sorted')
                    """, new { UserId = userId, ItemId = id }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                if (item is null)
                {
                    return "Diese Aufgabe gibt es nicht.";
                }
            }

            string? standardName = null;
            if (standardId is { } sid)
            {
                standardName = await connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
                    """
                    select s.name from challenge_standards s join challenges c on c.id = s.challenge_id and c.user_id = s.user_id
                    where s.id = @Id and s.user_id = @UserId and s.kind = 'focus' and c.ended_on is null
                    """, new { UserId = userId, Id = sid }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                if (standardName is null)
                {
                    return "Diesen Standard gibt es nicht.";
                }
            }

            var test = music == "test" ? await TestStartedAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false) : null;
            var inTest = test is { } started && BlockRules.TestRunning(started, today);
            var chosen = music == "test" ? "classic" : music!;
            if (inTest)
            {
                var sofar = await connection.QueryAsync<string>(new CommandDefinition(
                    "select music from focus_blocks where user_id = @UserId and music_test and started_at >= @From",
                    new { UserId = userId, From = BerlinStart(test!.Value) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                chosen = BlockRules.NextTestMusic(sofar);
            }

            await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into focus_blocks (user_id, item_id, project_id, title, started_at, kind, planned_minutes, break_minutes, music, music_test, standard_id)
                values (@UserId, @ItemId, @ProjectId, @Title, @Now, 'block', @Focus, @Pause, @Music, @InTest, @StandardId)
                """,
                new
                {
                    UserId = userId,
                    ItemId = itemId,
                    ProjectId = item?.ProjectId,
                    Title = item?.Title ?? standardName ?? "Fokus",
                    Now = now,
                    Focus = (short)focus,
                    Pause = (short)pause,
                    Music = chosen,
                    InTest = inTest,
                    StandardId = standardId,
                }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return (string?)null;
        }, cancellationToken);
    }

    /// <summary>Ends the running block, early or after the break, with a rating if the person gave one. Counts the focus minutes up to the end.</summary>
    public Task<bool> EndBlockAsync(Guid userId, string? rating, CancellationToken cancellationToken = default)
        => rating is not null && BlockRules.Ratings.All(r => r.Code != rating)
            ? Task.FromResult(false)
            : database.AsUserAsync(userId, async (connection, transaction) =>
            {
                var now = time.GetUtcNow();
                var block = await connection.QuerySingleOrDefaultAsync<(Guid Id, DateTime StartedAt, short Planned, short Break, Guid? ProjectId)?>(new CommandDefinition(
                    "select id, started_at, planned_minutes, break_minutes, project_id from focus_blocks where user_id = @UserId and ended_at is null and kind = 'block' for update",
                    new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                if (block is not { } found)
                {
                    return false;
                }

                var start = new DateTimeOffset(found.StartedAt, TimeSpan.Zero);
                var last = start.AddMinutes(found.Planned + found.Break);
                var end = now < last ? now : last;
                await connection.ExecuteAsync(new CommandDefinition(
                    "update focus_blocks set ended_at = @End, minutes = @Minutes, rating = @Rating where id = @Id and user_id = @UserId",
                    new { UserId = userId, found.Id, End = end, Minutes = BlockRules.FocusMinutes(start, found.Planned, end), Rating = rating }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                await ProjectRepository.TouchAsync(connection, transaction, userId, found.ProjectId, now, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);

    /// <summary>Focus standards of the running challenge, for the start form.</summary>
    public async Task<IReadOnlyList<(Guid Id, string Name)>> FocusStandardsAsync(Guid userId, CancellationToken cancellationToken = default)
        => [.. await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(Guid, string)>(new CommandDefinition(
            """
            select s.id, s.name from challenge_standards s join challenges c on c.id = s.challenge_id and c.user_id = s.user_id
            where s.user_id = @UserId and s.kind = 'focus' and c.ended_on is null order by s.position, s.id
            """, new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];

    /// <summary>The music test: its state, or null when none was started. The next music too, while it runs.</summary>
    public Task<(MusicTestState? State, string? Next)> TestAsync(Guid userId, DateOnly today, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            if (await TestStartedAsync(connection, transaction, userId, cancellationToken).ConfigureAwait(false) is not { } started)
            {
                return ((MusicTestState?)null, (string?)null);
            }

            var blocks = (await connection.QueryAsync<(string Music, string? Rating)>(new CommandDefinition(
                "select music, rating from focus_blocks where user_id = @UserId and music_test and started_at >= @From",
                new { UserId = userId, From = BerlinStart(started) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            return (BlockRules.Evaluate(blocks, started, today), BlockRules.TestRunning(started, today) ? BlockRules.NextTestMusic(blocks.Select(b => b.Music)) : null);
        }, cancellationToken);

    public Task<int> StartTestAsync(Guid userId, DateOnly today, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into music_tests (user_id, started_on) values (@UserId, @Today) on conflict (user_id) do update set started_on = excluded.started_on",
            new { UserId = userId, Today = today.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public Task<int> EndTestAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from music_tests where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    private static async Task<DateOnly?> TestStartedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, CancellationToken cancellationToken)
        => await connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition(
            "select started_on from music_tests where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) is { } day
            ? DateOnly.FromDateTime(day)
            : null;

    private static DateTimeOffset BerlinStart(DateOnly day)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>
    /// A forgotten stopwatch ends after 16 hours, a block once its break is an hour past. Neither blocks a new start.
    /// A forgotten block keeps its planned focus minutes and no rating.
    /// </summary>
    private static Task<int> CloseForgottenAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(
            """
            update focus_blocks set
              ended_at = case when kind = 'block' then started_at + make_interval(mins => planned_minutes + break_minutes) else coalesce(paused_at, started_at + @MaxRun) end,
              minutes = case when kind = 'block' then planned_minutes
                else greatest(0, round((extract(epoch from (coalesce(paused_at, started_at + @MaxRun) - started_at)) - pause_seconds) / 60))::int end,
              paused_at = null
            where user_id = @UserId and ended_at is null
              and ((kind = 'stopwatch' and started_at < @Now - @MaxRun)
                or (kind = 'block' and started_at + make_interval(mins => planned_minutes + break_minutes) < @Now - @Grace))
            """,
            new { UserId = userId, Now = now, MaxRun, BlockRules.Grace }, transaction, cancellationToken: cancellationToken));

    /// <summary>Pause or go on. Paused time does not count.</summary>
    public Task<bool> PauseAsync(Guid userId, bool pause, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) => await connection.ExecuteAsync(new CommandDefinition(
            pause
                ? "update focus_blocks set paused_at = @Now where user_id = @UserId and ended_at is null and paused_at is null and kind = 'stopwatch'"
                : "update focus_blocks set pause_seconds = pause_seconds + greatest(0, extract(epoch from (@Now - paused_at)))::int, paused_at = null where user_id = @UserId and ended_at is null and paused_at is not null and kind = 'stopwatch'",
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
                where user_id = @UserId and ended_at is null and kind = 'stopwatch'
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
