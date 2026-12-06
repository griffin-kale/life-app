using Dapper;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Security;
using Npgsql;

namespace Life.Web.Seasons;

/// <summary>The challenge of one person: one open at a time, marks only for today, jokers by the rules.</summary>
public sealed class ChallengeRepository(Database database, BerlinClock clock)
{
    /// <summary>The open challenge with standards, jokers and marks. Null when there is none.</summary>
    public Task<Challenge?> OpenAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => LoadAsync(connection, transaction, userId, false, cancellationToken), cancellationToken);

    public Task<Guid> StartAsync(Guid userId, string? name, int days, DateOnly startsOn, IEnumerable<string?> standards, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(name, ChallengeRules.MaxName);
        if (clean.Length < 2)
        {
            throw new SeasonRuleException("Gib der Challenge einen Namen.");
        }

        if (!ChallengeRules.Lengths.Contains(days))
        {
            throw new SeasonRuleException("Diese Länge gibt es nicht.");
        }

        var today = clock.Today;
        if (startsOn < today || startsOn > today.AddDays(1))
        {
            throw new SeasonRuleException("Eine Challenge startet heute oder morgen.");
        }

        var names = ChallengeRules.CheckStandards(standards);
        return GuardedAsync(userId, async (connection, transaction) =>
        {
            var id = await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
                "insert into challenges (user_id, name, starts_on, days, jokers) values (@UserId, @Name, @StartsOn, @Days, @Jokers) returning id",
                new { UserId = userId, Name = clean, StartsOn = Date(startsOn), Days = days, Jokers = ChallengeRules.JokersFor(days) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            for (var position = 0; position < names.Count; position++)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "insert into challenge_standards (challenge_id, user_id, name, position) values (@Id, @UserId, @Name, @Position)",
                    new { Id = id, UserId = userId, Name = names[position], Position = position }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return id;
        }, cancellationToken);
    }

    /// <summary>Marks a standard for today: 0 empty, 1 half, 2 full. False outside the challenge days and for foreign standards.</summary>
    public Task<bool> MarkAsync(Guid userId, Guid standardId, int value, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var today = clock.Today;
            if (await LoadAsync(connection, transaction, userId, true, cancellationToken).ConfigureAwait(false) is not { } challenge
                || challenge.Standards.All(s => s.Id != standardId)
                || ChallengeRules.DayNumber(challenge.StartsOn, today, challenge.JokerDays, challenge.Days) < 1
                || value is < 0 or > 2)
            {
                return false;
            }

            if (value == 0)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "delete from challenge_marks where standard_id = @Id and user_id = @UserId and day = @Day",
                    new { Id = standardId, UserId = userId, Day = Date(today) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                return true;
            }

            await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into challenge_marks (standard_id, user_id, day, value) values (@Id, @UserId, @Day, @Value)
                on conflict (standard_id, day) do update set value = excluded.value
                """,
                new { Id = standardId, UserId = userId, Day = Date(today), Value = (short)value }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Sets or takes back a joker. Marks of a day that becomes a joker stay stored but no longer count.</summary>
    public Task<bool> JokerAsync(Guid userId, DateOnly day, bool set, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            if (await LoadAsync(connection, transaction, userId, true, cancellationToken).ConfigureAwait(false) is not { } challenge)
            {
                return false;
            }

            if (ChallengeRules.JokerError(challenge, day, clock.Today, clock.MinuteOfDay, set) is { } error)
            {
                throw new SeasonRuleException(error);
            }

            await connection.ExecuteAsync(new CommandDefinition(
                set
                    ? "insert into challenge_jokers (challenge_id, user_id, day) values (@Id, @UserId, @Day)"
                    : "delete from challenge_jokers where challenge_id = @Id and user_id = @UserId and day = @Day",
                new { challenge.Id, UserId = userId, Day = Date(day) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Closes the open challenge today. Its days stay stored.</summary>
    public Task<int> EndAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update challenges set ended_on = @Today where user_id = @UserId and ended_on is null",
            new { UserId = userId, Today = Date(clock.Today) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public async Task<IReadOnlyList<string>> ContextLinesAsync(Guid userId, CancellationToken cancellationToken = default)
        => await OpenAsync(userId, cancellationToken).ConfigureAwait(false) is { } challenge ? ChallengeRules.ContextLines(challenge, clock.Today) : [];

    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    private static async Task<Challenge?> LoadAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, bool forUpdate, CancellationToken cancellationToken)
    {
        var row = await connection.QueryFirstOrDefaultAsync<(Guid Id, string Name, DateTime StartsOn, int Days, int Jokers)?>(new CommandDefinition(
            forUpdate
                ? "select id, name, starts_on, days, jokers from challenges where user_id = @UserId and ended_on is null for update"
                : "select id, name, starts_on, days, jokers from challenges where user_id = @UserId and ended_on is null",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (row is not { } challenge)
        {
            return null;
        }

        var standards = await connection.QueryAsync<(Guid Id, string Name, string Kind)>(new CommandDefinition(
            "select id, name, kind from challenge_standards where challenge_id = @Id and user_id = @UserId order by position, id",
            new { challenge.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var jokers = await connection.QueryAsync<DateTime>(new CommandDefinition(
            "select day from challenge_jokers where challenge_id = @Id and user_id = @UserId order by day",
            new { challenge.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var marks = await connection.QueryAsync<(Guid StandardId, DateTime Day, short Value)>(new CommandDefinition(
            """
            select m.standard_id, m.day, m.value from challenge_marks m join challenge_standards s on s.id = m.standard_id
            where s.challenge_id = @Id and m.user_id = @UserId
            """,
            new { challenge.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return new Challenge(challenge.Id, challenge.Name, DateOnly.FromDateTime(challenge.StartsOn), challenge.Days, challenge.Jokers,
            [.. standards.Select(s => new Standard(s.Id, s.Name, s.Kind))],
            [.. jokers.Select(DateOnly.FromDateTime)],
            marks.ToDictionary(m => (m.StandardId, DateOnly.FromDateTime(m.Day)), m => (int)m.Value));
    }

    private async Task<T> GuardedAsync<T>(Guid userId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await database.AsUserAsync(userId, work, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation && error.ConstraintName == "challenges_one_open")
        {
            throw new SeasonRuleException(ChallengeRules.OpenMessage);
        }
        catch (PostgresException error) when (error.SqlState == "LF002")
        {
            throw new SeasonRuleException(ChallengeRules.StandardLimitMessage);
        }
    }
}
