using Dapper;
using Life.Web.Data;

namespace Life.Web.Settings;

/// <summary>Whether this request belongs to a person with "Ruhig" switched on. Set once per request by the session middleware.</summary>
public sealed record Quiet(bool On);

/// <summary>The one switch "Ruhig" of a person. It only hides; nothing is deleted.</summary>
public sealed class QuietStore(Database database)
{
    public async Task<bool> IsOnAsync(Guid userId, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "select quiet from users where id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);

    public Task<int> SetAsync(Guid userId, bool on, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update users set quiet = @On where id = @UserId", new { UserId = userId, On = on }, transaction, cancellationToken: cancellationToken)), cancellationToken);
}
