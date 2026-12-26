using Dapper;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Core;

/// <summary>What of the day is done: sport entered in Life, and whether the evening routine closed the day.</summary>
public sealed record CoreFacts(bool SportDone, bool Closed);

/// <summary>Sport and the evening routine of one person. The answer of the evening is free text: it stays in Life and never goes to Claude.</summary>
public sealed class CoreRepository(Database database, BerlinClock clock)
{
    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    /// <summary>One tick per day: the day is part of the id.</summary>
    private string SportId => "sport-" + clock.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private DateOnly RoutineDay => CoreRules.RoutineDay(clock.Today, clock.MinuteOfDay);

    /// <summary>A workout WHOOP noticed by itself does not tick the sport of the day; only what the person entered does.</summary>
    public Task<CoreFacts> FactsAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<CoreFacts>(new CommandDefinition(
            """
            select exists (select 1 from workouts where user_id = @UserId and day = @Today and source = 'life') as SportDone,
              exists (select 1 from checkins where user_id = @UserId and kind = 'evening' and day = @Evening and answers -> 'closed' = 'true'::jsonb) as Closed
            """,
            new { UserId = userId, Today = Date(clock.Today), Evening = Date(RoutineDay) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Whether sport is done today, and whether the tick came from the sport page.</summary>
    public Task<(bool Done, bool Ticked)> SportAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<(bool, bool)>(new CommandDefinition(
            "select count(*) > 0, coalesce(bool_or(external_id = @ExternalId), false) from workouts where user_id = @UserId and day = @Today and source = 'life'",
            new { UserId = userId, Today = Date(clock.Today), ExternalId = SportId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Ticks the sport of today. A second tick on the same day changes nothing.</summary>
    public Task<int> LogSportAsync(Guid userId, string kind = "strength", CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into workouts (user_id, source, external_id, day, kind, minutes, zone2_minutes)
            values (@UserId, 'life', @ExternalId, @Day, @Kind, @Minutes, @Zone2) on conflict do nothing
            """,
            new { UserId = userId, ExternalId = SportId, Day = Date(clock.Today), Kind = CoreRules.SportKind(kind), Minutes = CoreRules.SportMinutes, Zone2 = CoreRules.SportKind(kind) == "zone2" ? CoreRules.SportMinutes : (int?)null },
            transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Takes back only the tick of the sport page, nothing entered elsewhere.</summary>
    public Task<int> UndoSportAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from workouts where user_id = @UserId and source = 'life' and external_id = @ExternalId",
            new { UserId = userId, ExternalId = SportId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public async Task<string> ReflectionAsync(Guid userId, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "select answers ->> 'made' from checkins where user_id = @UserId and kind = 'evening' and day = @Day",
            new { UserId = userId, Day = Date(RoutineDay) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) ?? "";

    /// <summary>Keeps the answer of the evening next to what the evening check-in may hold. False when it is empty.</summary>
    public async Task<bool> SaveReflectionAsync(Guid userId, string? text, CancellationToken cancellationToken = default)
    {
        var clean = (text ?? "").Replace("\0", "", StringComparison.Ordinal).Trim();
        if (clean.Length == 0)
        {
            return false;
        }

        await MergeAsync(userId, new { made = clean.Length > CoreRules.MaxReflection ? clean[..CoreRules.MaxReflection] : clean }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task CloseAsync(Guid userId, CancellationToken cancellationToken = default) => MergeAsync(userId, new { closed = true }, cancellationToken);

    /// <summary>The kind of rest used last among the given ones, else null.</summary>
    public Task<string?> LastRestAsync(Guid userId, IReadOnlyList<string> kinds, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "select kind from rest_sessions where user_id = @UserId and kind = any(@Kinds) order by created_at desc limit 1",
            new { UserId = userId, Kinds = kinds.ToArray() }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    private Task<int> MergeAsync(Guid userId, object answers, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into checkins (user_id, kind, day, answers) values (@UserId, 'evening', @Day, @Answers::jsonb)
            on conflict (user_id, kind, day) do update set answers = checkins.answers || excluded.answers
            """,
            new { UserId = userId, Day = Date(RoutineDay), Answers = System.Text.Json.JsonSerializer.Serialize(answers) }, transaction, cancellationToken: cancellationToken)), cancellationToken);
}
