using Dapper;
using Life.Web.Configuration;
using Npgsql;

namespace Life.Web.Data;

/// <summary>
/// The only way to the database. Every call runs in a transaction that sets its context first,
/// so row level security decides what is visible. There is no access without a context.
/// </summary>
public sealed class Database(SecretFiles secrets) : IAsyncDisposable
{
    private readonly NpgsqlDataSource dataSource = NpgsqlDataSource.Create(secrets.AppConnectionString);

    public Task<T> AsUserAsync<T>(Guid userId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken = default)
        => WithContextAsync("app.user_id", userId.ToString("D"), work, cancellationToken);

    public Task<T> AsSessionAsync<T>(string tokenHashHex, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken = default)
        => WithContextAsync("app.session_token_hash", tokenHashHex, work, cancellationToken);

    private async Task<T> WithContextAsync<T>(string key, string value, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition("select set_config(@Key, @Value, true)", new { Key = key, Value = value }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var result = await work(connection, transaction).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
