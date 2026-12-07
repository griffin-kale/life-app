using Dapper;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Security;
using Npgsql;

namespace Life.Web.Seasons;

/// <summary>The season of one person. The limits of three are held by the database; this class turns them into kind sentences.</summary>
public sealed class SeasonRepository(Database database, BerlinClock clock, Life.Web.Claude.ClaudeClient claude)
{
    /// <summary>The season that runs or is planned, with goals, routines and this week's ratings. Null when there is none.</summary>
    public Task<Season?> CurrentAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var today = clock.Today;
            var row = await connection.QueryFirstOrDefaultAsync<(Guid Id, DateTime StartsOn, DateTime EndsOn, string Motto)?>(new CommandDefinition(
                "select id, starts_on, ends_on, motto from seasons where user_id = @UserId and ends_on >= @Today order by starts_on limit 1",
                new { UserId = userId, Today = Date(today) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (row is not { } season)
            {
                return null;
            }

            var goals = await connection.QueryAsync<(Guid Id, string Area, string Title, int? Target, int Progress, string IfText, string ThenText)>(new CommandDefinition(
                "select id, area, title, target, progress, if_text, then_text from season_goals where season_id = @Id and user_id = @UserId order by created_at, id",
                new { season.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var routines = (await connection.QueryAsync<(Guid Id, Guid GoalId, string Title, string Kind, string? Rating)>(new CommandDefinition(
                """
                select r.id, r.goal_id, r.title, r.kind, w.rating
                from routines r join season_goals g on g.id = r.goal_id
                left join routine_weeks w on w.routine_id = r.id and w.monday = @Monday
                where g.season_id = @Id and r.user_id = @UserId order by r.position, r.id
                """,
                new { season.Id, UserId = userId, Monday = Date(SeasonRules.Monday(today)) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            return new Season(season.Id, DateOnly.FromDateTime(season.StartsOn), DateOnly.FromDateTime(season.EndsOn), season.Motto,
                [.. goals.Select(g => new SeasonGoal(g.Id, g.Area, g.Title, g.Target, g.Progress, g.IfText, g.ThenText,
                    [.. routines.Where(r => r.GoalId == g.Id).Select(r => new Routine(r.Id, r.Title, r.Kind, r.Rating))]))]);
        }, cancellationToken);

    public Task<Guid> StartAsync(Guid userId, DateOnly startsOn, string? motto, CancellationToken cancellationToken = default)
    {
        if (SeasonRules.StartError(startsOn, clock.Today) is { } error)
        {
            throw new SeasonRuleException(error);
        }

        return GuardedAsync(userId, SeasonRules.GoalLimitMessage, (connection, transaction) => connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
            "insert into seasons (user_id, starts_on, ends_on, motto) values (@UserId, @StartsOn, @EndsOn, @Motto) returning id",
            new { UserId = userId, StartsOn = Date(startsOn), EndsOn = Date(SeasonRules.End(startsOn)), Motto = ProjectRules.Clean(motto, SeasonRules.MaxMotto) }, transaction, cancellationToken: cancellationToken)), cancellationToken);
    }

    public Task<int> SaveMottoAsync(Guid userId, Guid seasonId, string? motto, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update seasons set motto = @Motto where id = @Id and user_id = @UserId",
            new { Id = seasonId, UserId = userId, Motto = ProjectRules.Clean(motto, SeasonRules.MaxMotto) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Removes a season with its goals and routines. Only the person can do that, and only on purpose.</summary>
    public Task<int> DiscardAsync(Guid userId, Guid seasonId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from seasons where id = @Id and user_id = @UserId", new { Id = seasonId, UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Adds a goal. Null when the season is not the person's.</summary>
    public Task<Guid?> AddGoalAsync(Guid userId, Guid seasonId, string? area, string? title, int? target, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(title, SeasonRules.MaxTitle);
        if (clean.Length < 3)
        {
            throw new SeasonRuleException("Schreib das Ziel in ein paar Worten auf.");
        }

        if (!ProjectRules.Areas.Any(a => a.Code == area))
        {
            throw new SeasonRuleException("Diesen Lebensbereich gibt es nicht.");
        }

        return GuardedAsync(userId, SeasonRules.GoalLimitMessage, (connection, transaction) => connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            """
            insert into season_goals (season_id, user_id, area, title, target)
            select s.id, @UserId, @Area, @Title, @Target from seasons s where s.id = @SeasonId and s.user_id = @UserId
            returning id
            """,
            new { SeasonId = seasonId, UserId = userId, Area = area, Title = clean, Target = target }, transaction, cancellationToken: cancellationToken)), cancellationToken);
    }

    public Task<bool> ChangeGoalAsync(Guid userId, Guid goalId, string? title, int? target, int progress, string? ifText, string? thenText, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(title, SeasonRules.MaxTitle);
        if (clean.Length < 3)
        {
            throw new SeasonRuleException("Schreib das Ziel in ein paar Worten auf.");
        }

        return database.AsUserAsync(userId, async (connection, transaction) => await connection.ExecuteAsync(new CommandDefinition(
            "update season_goals set title = @Title, target = @Target, progress = @Progress, if_text = @IfText, then_text = @ThenText where id = @Id and user_id = @UserId",
            new
            {
                Id = goalId,
                UserId = userId,
                Title = clean,
                Target = target,
                Progress = SeasonRules.Progress(progress),
                IfText = ProjectRules.Clean(ifText, SeasonRules.MaxIf),
                ThenText = ProjectRules.Clean(thenText, SeasonRules.MaxThen),
            }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1, cancellationToken);
    }

    /// <summary>Counts a goal one up or one down, never below zero.</summary>
    public Task<bool> StepAsync(Guid userId, Guid goalId, bool up, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) => await connection.ExecuteAsync(new CommandDefinition(
            "update season_goals set progress = least(@Max, greatest(0, progress + @Delta)) where id = @Id and user_id = @UserId",
            new { Id = goalId, UserId = userId, Delta = up ? 1 : -1, Max = SeasonRules.MaxTarget }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1, cancellationToken);

    public Task<int> RemoveGoalAsync(Guid userId, Guid goalId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from season_goals where id = @Id and user_id = @UserId", new { Id = goalId, UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Adds a routine to a goal. False when the goal is not the person's.</summary>
    public async Task<bool> AddRoutineAsync(Guid userId, Guid goalId, string? title, string? kind, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(title, SeasonRules.MaxRoutineTitle);
        if (clean.Length < 3)
        {
            throw new SeasonRuleException("Schreib die Routine in ein paar Worten auf.");
        }

        return await GuardedAsync(userId, SeasonRules.RoutineLimitMessage, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into routines (goal_id, user_id, title, kind, position)
            select g.id, @UserId, @Title, @Kind, (select coalesce(max(position), 0) + 1 from routines where goal_id = g.id)
            from season_goals g where g.id = @GoalId and g.user_id = @UserId
            """,
            new { GoalId = goalId, UserId = userId, Title = clean, Kind = SeasonRules.KindOrDefault(kind) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;
    }

    public Task<int> RemoveRoutineAsync(Guid userId, Guid routineId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from routines where id = @Id and user_id = @UserId", new { Id = routineId, UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Rates a routine for the running week. Only works while its season runs; an unknown rating clears it.</summary>
    public Task<bool> RateAsync(Guid userId, Guid routineId, string? rating, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var today = Date(clock.Today);
            var monday = Date(SeasonRules.Monday(clock.Today));
            if (!SeasonRules.IsRating(rating))
            {
                return await connection.ExecuteAsync(new CommandDefinition(
                    "delete from routine_weeks where routine_id = @Id and user_id = @UserId and monday = @Monday",
                    new { Id = routineId, UserId = userId, Monday = monday }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
            }

            return await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into routine_weeks (routine_id, user_id, monday, rating)
                select r.id, @UserId, @Monday, @Rating
                from routines r join season_goals g on g.id = r.goal_id join seasons s on s.id = g.season_id
                where r.id = @Id and r.user_id = @UserId and s.starts_on <= @Today and s.ends_on >= @Today
                on conflict (routine_id, monday) do update set rating = excluded.rating
                """,
                new { Id = routineId, UserId = userId, Monday = monday, Rating = rating, Today = today }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
        }, cancellationToken);

    /// <summary>Claude suggests routines and a then-sentence for one goal of the person. Nothing is saved; the person takes over what fits.</summary>
    public async Task<RoutineSuggestion?> SuggestRoutinesAsync(Guid userId, Guid goalId, CancellationToken cancellationToken = default)
    {
        if ((await CurrentAsync(userId, cancellationToken).ConfigureAwait(false))?.Goals.FirstOrDefault(g => g.Id == goalId) is not { } goal)
        {
            return null;
        }

        try
        {
            return SeasonRules.CheckSuggestion(await claude.AskJsonAsync(userId, SeasonRules.SuggestionPrompt(goal), Life.Web.Claude.ClaudeModel.Standard, 500, cancellationToken).ConfigureAwait(false), goal);
        }
        catch (Exception error) when (error is Life.Web.Claude.ClaudeUnavailableException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> ContextLinesAsync(Guid userId, CancellationToken cancellationToken = default)
        => await CurrentAsync(userId, cancellationToken).ConfigureAwait(false) is { } season ? SeasonRules.ContextLines(season, clock.Today) : [];

    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    private async Task<T> GuardedAsync<T>(Guid userId, string limitMessage, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await database.AsUserAsync(userId, work, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == "LF002")
        {
            throw new SeasonRuleException(limitMessage);
        }
        catch (PostgresException error) when (error.SqlState == "LF003")
        {
            throw new SeasonRuleException(SeasonRules.OverlapMessage);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation && error.ConstraintName == "season_goals_season_id_area_key")
        {
            throw new SeasonRuleException(SeasonRules.AreaTakenMessage);
        }
    }
}
