using Dapper;
using Life.Web.Configuration;
using Npgsql;

namespace Life.Web.Data;

/// <summary>The transaction contexts row level security knows. Nothing else can be set.</summary>
public enum DbContextKey
{
    UserId,
    SessionTokenHash,
    CredentialId,
    CeremonyHash,
    RateKey,
    Setup,
    Worker,
    OAuthState,
    LoginEmail,
    LoginFlow,
}

/// <summary>
/// The only way to the database. Every call runs in a transaction that sets its context first,
/// so row level security decides what is visible. There is no access without a context.
/// </summary>
public sealed class Database(SecretFiles secrets) : IAsyncDisposable
{
    private readonly NpgsqlDataSource dataSource = NpgsqlDataSource.Create(secrets.AppConnectionString);

    public Task<T> AsUserAsync<T>(Guid userId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken = default)
        => InContextAsync([(DbContextKey.UserId, userId.ToString("D"))], work, cancellationToken);

    public Task<T> AsSessionAsync<T>(string tokenHashHex, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken = default)
        => InContextAsync([(DbContextKey.SessionTokenHash, tokenHashHex)], work, cancellationToken);

    public async Task<T> InContextAsync<T>(IReadOnlyList<(DbContextKey Key, string Value)> contexts, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(work);
        if (contexts.Count == 0)
        {
            throw new ArgumentException("A transaction needs at least one context.", nameof(contexts));
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (key, value) in contexts)
        {
            await connection.ExecuteAsync(new CommandDefinition("select set_config(@Key, @Value, true)", new { Key = Name(key), Value = value }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        var result = await work(connection, transaction).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    private static string Name(DbContextKey key) => key switch
    {
        DbContextKey.UserId => "app.user_id",
        DbContextKey.SessionTokenHash => "app.session_token_hash",
        DbContextKey.CredentialId => "app.credential_id",
        DbContextKey.CeremonyHash => "app.ceremony_hash",
        DbContextKey.RateKey => "app.rate_key",
        DbContextKey.Setup => "app.setup",
        DbContextKey.Worker => "app.worker",
        DbContextKey.OAuthState => "app.oauth_state",
        DbContextKey.LoginEmail => "app.login_email",
        DbContextKey.LoginFlow => "app.login_flow",
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
