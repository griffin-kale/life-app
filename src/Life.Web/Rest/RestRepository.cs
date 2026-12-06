using Dapper;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Rest;

public sealed record RestWeek(int Minutes, int Days);

/// <summary>Rest sessions of one person: only kind, day and length. Nothing of it goes to Claude.</summary>
public sealed class RestRepository(Database database, BerlinClock clock)
{
    /// <summary>Keeps a session. False under a minute, over the longest sensible length or for an unknown kind.</summary>
    public Task<bool> LogAsync(Guid userId, string? kind, int seconds, CancellationToken cancellationToken = default)
        => RestRules.Find(kind) is not { } template || seconds < RestRules.MinSeconds || seconds > RestRules.Longest(template)
            ? Task.FromResult(false)
            : database.AsUserAsync(userId, async (connection, transaction) => await connection.ExecuteAsync(new CommandDefinition(
                "insert into rest_sessions (user_id, day, kind, seconds) values (@UserId, @Day, @Kind, @Seconds)",
                new { UserId = userId, Day = clock.Today.ToDateTime(TimeOnly.MinValue), Kind = template.Kind, Seconds = seconds }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1, cancellationToken);

    /// <summary>Minutes and days with rest since Monday.</summary>
    public Task<RestWeek> WeekAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleAsync<RestWeek>(new CommandDefinition(
            "select coalesce(round(sum(seconds) / 60.0), 0)::int as Minutes, count(distinct day)::int as Days from rest_sessions where user_id = @UserId and day >= @Monday",
            new { UserId = userId, Monday = monday.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)), cancellationToken);
    }
}
