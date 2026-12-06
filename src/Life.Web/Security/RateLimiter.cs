using System.Security.Cryptography;
using Dapper;
using Life.Web.Data;

namespace Life.Web.Security;

/// <summary>Rate limit in the database. The key is the hash of a purpose, never an address or a mail.</summary>
public sealed class RateLimiter(Database database, TimeProvider clock)
{
    /// <summary>Counts one attempt. False when the purpose already used up its attempts in the current window.</summary>
    public async Task<bool> AllowAsync(string purpose, int limit, TimeSpan window, CancellationToken cancellationToken = default)
    {
        var key = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(purpose));
        var now = clock.GetUtcNow();
        var hits = await database.InContextAsync([(DbContextKey.RateKey, Convert.ToHexStringLower(key))], (connection, transaction) => connection.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            insert into rate_limits (key, window_start, hits) values (@Key, @Now, 1)
            on conflict (key) do update set
              hits = case when rate_limits.window_start < @WindowStart then 1 else rate_limits.hits + 1 end,
              window_start = case when rate_limits.window_start < @WindowStart then @Now else rate_limits.window_start end
            returning hits
            """,
            new { Key = key, Now = now, WindowStart = now - window }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return hits <= limit;
    }
}
