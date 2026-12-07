using Dapper;
using Life.Web.Data;
using Life.Web.Security;
using Npgsql;

namespace Life.Web.Projects;

public sealed class Project
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public string Area { get; set; } = "work";

    public string Status { get; set; } = "active";

    public string NextStep { get; set; } = "";

    public decimal HoursPerWeek { get; set; }

    public int? Percent { get; set; }

    public string? HandedTo { get; set; }

    public DateTime MovedAt { get; set; }

    /// <summary>Focus minutes since Monday.</summary>
    public int MinutesThisWeek { get; set; }

    public int OpenItems { get; set; }
}

public sealed record ProjectChange(string? Name = null, string? NextStep = null, decimal? HoursPerWeek = null, int? Percent = null, string? Status = null, string? HandedTo = null);

/// <summary>What could not be done, as a sentence the interface may show.</summary>
public sealed class ProjectRuleException(string publicMessage) : Exception(publicMessage);

/// <summary>Projects per person. At most three are active; every write here checks the limit, and the database holds it too. Nothing is deleted.</summary>
public sealed class ProjectRepository(Database database, BerlinClock clock, TimeProvider time)
{
    public Task<IReadOnlyList<Project>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync<IReadOnlyList<Project>>(userId, async (connection, transaction) => (await connection.QueryAsync<Project>(new CommandDefinition(
            """
            select p.id as Id, p.name as Name, p.area as Area, p.status as Status, p.next_step as NextStep, p.hours_per_week as HoursPerWeek,
              p.percent as Percent, p.handed_to as HandedTo, p.moved_at as MovedAt,
              coalesce((select sum(greatest(0, extract(epoch from (coalesce(f.ended_at, f.paused_at, @Now) - f.started_at)) - f.pause_seconds) / 60)
                from focus_blocks f where f.user_id = @UserId and f.project_id = p.id and f.started_at >= @WeekStart), 0)::int as MinutesThisWeek,
              (select count(*)::int from items i where i.user_id = @UserId and i.project_id = p.id and i.status = 'sorted' and i.merged_into is null) as OpenItems
            from projects p where p.user_id = @UserId
            order by (p.status = 'active') desc, p.moved_at desc
            """,
            new { UserId = userId, Now = time.GetUtcNow(), WeekStart = clock.WeekStart.ToUniversalTime() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList(), cancellationToken);

    public async Task<Project?> FindAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default)
        => (await ListAsync(userId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(p => p.Id == projectId);

    /// <summary>Creates a project. Active only below the limit; with <paramref name="active"/> false it starts parked.</summary>
    public Task<Guid> CreateAsync(Guid userId, string? name, string? area, decimal? hoursPerWeek, string? nextStep, bool active = true, CancellationToken cancellationToken = default)
    {
        var cleanName = ProjectRules.Clean(name, ProjectRules.MaxName);
        if (cleanName.Length < 2)
        {
            throw new ProjectRuleException("Gib dem Projekt einen Namen.");
        }

        var hours = ProjectRules.Hours(hoursPerWeek ?? 4) ?? throw new ProjectRuleException("Stunden pro Woche: zwischen 0,5 und 40.");
        return GuardedAsync(userId, async (connection, transaction) =>
        {
            if (active && await ActiveCountAsync(connection, transaction, userId, null, cancellationToken).ConfigureAwait(false) >= ProjectRules.Limit)
            {
                throw new ProjectRuleException(ProjectRules.LimitMessage);
            }

            return await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
                "insert into projects (user_id, name, area, status, next_step, hours_per_week) values (@UserId, @Name, @Area, @Status, @NextStep, @Hours) returning id",
                new { UserId = userId, Name = cleanName, Area = ProjectRules.AreaOrDefault(area), Status = active ? "active" : "parked", NextStep = ProjectRules.Clean(nextStep, ProjectRules.MaxNextStep), Hours = hours },
                transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>Changes a project. A status change checks the limit and moves the project's open items along.</summary>
    public Task<bool> ChangeAsync(Guid userId, Guid projectId, ProjectChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        return GuardedAsync(userId, async (connection, transaction) =>
        {
            var current = await connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
                "select status from projects where id = @Id and user_id = @UserId for update", new { Id = projectId, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (current is null)
            {
                return false;
            }

            if (change.Status is not null && change.Status != current)
            {
                var error = ProjectRules.StatusChangeError(change.Status, await ActiveCountAsync(connection, transaction, userId, projectId, cancellationToken).ConfigureAwait(false));
                if (error is not null)
                {
                    throw new ProjectRuleException(error);
                }

                await connection.ExecuteAsync(new CommandDefinition(
                    """
                    update projects set status = @Status,
                      done_at = case when @Status = 'done' then @Now else done_at end,
                      moved_at = case when @Status = 'active' then @Now else moved_at end
                    where id = @Id and user_id = @UserId
                    """,
                    new { Id = projectId, UserId = userId, change.Status, Now = time.GetUtcNow() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                await MoveItemsAsync(connection, transaction, userId, projectId, change.Status, cancellationToken).ConfigureAwait(false);
            }

            if (change.NextStep is not null)
            {
                await connection.ExecuteAsync(new CommandDefinition("update projects set next_step = @Value, moved_at = @Now where id = @Id and user_id = @UserId",
                    new { Id = projectId, UserId = userId, Value = ProjectRules.Clean(change.NextStep, ProjectRules.MaxNextStep), Now = time.GetUtcNow() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            if (ProjectRules.Clean(change.Name, ProjectRules.MaxName) is { Length: >= 2 } newName)
            {
                await connection.ExecuteAsync(new CommandDefinition("update projects set name = @Value where id = @Id and user_id = @UserId",
                    new { Id = projectId, UserId = userId, Value = newName }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            if (change.HoursPerWeek is not null)
            {
                var hours = ProjectRules.Hours(change.HoursPerWeek) ?? throw new ProjectRuleException("Stunden pro Woche: zwischen 0,5 und 40.");
                await connection.ExecuteAsync(new CommandDefinition("update projects set hours_per_week = @Value where id = @Id and user_id = @UserId",
                    new { Id = projectId, UserId = userId, Value = hours }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            if (change.Percent is not null)
            {
                if (change.Percent is < 0 or > 100)
                {
                    throw new ProjectRuleException("Fortschritt zwischen 0 und 100 Prozent.");
                }

                await connection.ExecuteAsync(new CommandDefinition("update projects set percent = @Value where id = @Id and user_id = @UserId",
                    new { Id = projectId, UserId = userId, Value = change.Percent }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            if (change.HandedTo is not null)
            {
                var handedTo = ProjectRules.Clean(change.HandedTo, 60);
                await connection.ExecuteAsync(new CommandDefinition("update projects set handed_to = @Value where id = @Id and user_id = @UserId",
                    new { Id = projectId, UserId = userId, Value = handedTo.Length == 0 ? null : handedTo }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>Swap for a fourth project: one of the active ones leaves (parked or handed over), the wanted one becomes active. One transaction.</summary>
    public Task<bool> SwapAsync(Guid userId, Guid inId, Guid outId, string? outTo, CancellationToken cancellationToken = default)
    {
        if (outTo is not ("parked" or "handed_over"))
        {
            throw new ProjectRuleException("Parken oder abgeben?");
        }

        return GuardedAsync(userId, async (connection, transaction) =>
        {
            var statuses = (await connection.QueryAsync<(Guid Id, string Status)>(new CommandDefinition(
                "select id, status from projects where user_id = @UserId and id = any(@Ids) for update", new { UserId = userId, Ids = new[] { inId, outId } }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToDictionary(r => r.Id, r => r.Status);
            if (!statuses.TryGetValue(outId, out var outStatus) || outStatus != "active")
            {
                throw new ProjectRuleException("Wähle eines der aktiven Projekte.");
            }

            if (!statuses.TryGetValue(inId, out var inStatus) || inStatus == "active")
            {
                throw new ProjectRuleException("Dieses Projekt lässt sich nicht aktivieren.");
            }

            await connection.ExecuteAsync(new CommandDefinition("update projects set status = @Status where id = @Id and user_id = @UserId",
                new { Id = outId, UserId = userId, Status = outTo }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            await MoveItemsAsync(connection, transaction, userId, outId, outTo, cancellationToken).ConfigureAwait(false);
            if (await ActiveCountAsync(connection, transaction, userId, inId, cancellationToken).ConfigureAwait(false) >= ProjectRules.Limit)
            {
                throw new ProjectRuleException(ProjectRules.LimitMessage);
            }

            await connection.ExecuteAsync(new CommandDefinition("update projects set status = 'active', moved_at = @Now where id = @Id and user_id = @UserId",
                new { Id = inId, UserId = userId, Now = time.GetUtcNow() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            await MoveItemsAsync(connection, transaction, userId, inId, "active", cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>Puts an item into one of the person's own projects, or takes it out with null.</summary>
    public Task<bool> AssignItemAsync(Guid userId, Guid itemId, Guid? projectId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            string? status = null;
            if (projectId is not null)
            {
                status = await connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
                    "select status from projects where id = @Id and user_id = @UserId", new { Id = projectId, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                if (status is null)
                {
                    return false;
                }
            }

            // Items of a project that is not active do not show up as suggestions or in the week.
            return await connection.ExecuteAsync(new CommandDefinition(
                """
                update items set project_id = @ProjectId, updated_at = now(),
                  pile = case when @Inactive and not on_today and pile in ('now', 'week') then 'parked' else pile end
                where id = @ItemId and user_id = @UserId
                """,
                new { UserId = userId, ItemId = itemId, ProjectId = projectId, Inactive = status is not null and not "active" }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
        }, cancellationToken);

    /// <summary>Movement: a task done or focus time on the project. Keeps the standstill counter current.</summary>
    internal static Task<int> TouchAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, Guid? projectId, DateTimeOffset now, CancellationToken cancellationToken)
        => projectId is null
            ? Task.FromResult(0)
            : connection.ExecuteAsync(new CommandDefinition("update projects set moved_at = @Now where id = @Id and user_id = @UserId", new { Id = projectId, UserId = userId, Now = now }, transaction, cancellationToken: cancellationToken));

    /// <summary>Items of a project that left the active ones leave suggestions and week. When it comes back they land in the week. The person's own list for today stays.</summary>
    private static Task<int> MoveItemsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, Guid projectId, string status, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(
            status switch
            {
                "active" => "update items set pile = 'week', pile_rank = 0 where project_id = @Id and user_id = @UserId and status = 'sorted' and not on_today and pile = 'parked'",
                "handed_over" => "update items set pile = 'delegate' where project_id = @Id and user_id = @UserId and status = 'sorted' and not on_today",
                _ => "update items set pile = 'parked' where project_id = @Id and user_id = @UserId and status = 'sorted' and not on_today and pile in ('now', 'week')",
            },
            new { Id = projectId, UserId = userId }, transaction, cancellationToken: cancellationToken));

    private static Task<int> ActiveCountAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, Guid? except, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "select count(*)::int from projects where user_id = @UserId and status = 'active' and (@Except::uuid is null or id <> @Except)", new { UserId = userId, Except = except }, transaction, cancellationToken: cancellationToken));

    /// <summary>One writer per person at a time, so two requests cannot both slip under the limit.</summary>
    private async Task<T> GuardedAsync<T>(Guid userId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await database.AsUserAsync(userId, async (connection, transaction) =>
            {
                await connection.ExecuteAsync(new CommandDefinition("select pg_advisory_xact_lock(4712, hashtext(@Key))", new { Key = userId.ToString("D") }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                return await work(connection, transaction).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == "LF001")
        {
            throw new ProjectRuleException(ProjectRules.LimitMessage);
        }
    }
}
