using Dapper;
using Npgsql;

namespace Life.Web.Core;

/// <summary>
/// The limit of three, for Today and for a week. Whoever fills a place takes the person's lock first,
/// so two taps at the same moment cannot both take the last one.
/// </summary>
public static class Places
{
    public static Task LockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition("select pg_advisory_xact_lock(hashtextextended(@Key, 29))", new { Key = userId.ToString("D") }, transaction, cancellationToken: cancellationToken));

    public static async Task<bool> TodayHasRoomAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, CancellationToken cancellationToken)
        => await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "select count(*)::int from items where user_id = @UserId and on_today and status in ('new', 'sorted')",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) < CoreRules.MaxThings;

    /// <summary>Finished things count too: three for the week are three, not three at a time.</summary>
    public static async Task<bool> WeekHasRoomAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, DateOnly monday, CancellationToken cancellationToken)
        => await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "select count(*)::int from items where user_id = @UserId and week_of = @Monday and status in ('new', 'sorted', 'done')",
            new { UserId = userId, Monday = monday.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) < CoreRules.MaxThings;
}
