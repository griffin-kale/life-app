using System.Security.Cryptography;
using Dapper;
using Life.Web.Data;

namespace Life.Web.Security;

/// <summary>Rate limit in the database. The key is the hash of a purpose, never an address or a mail.</summary>
public sealed class RateLimiter(Database database, TimeProvider clock)
{
    // Lives only in memory: after a restart nobody, the database included, can link a key to an address.
    private readonly byte[] salt = RandomNumberGenerator.GetBytes(32);

    /// <summary>
    /// Counts one attempt from the visitor's address: IPv4 whole, IPv6 by its /64, because one device rotates within it.
    /// Per address, so a stranger cannot lock the owner out. The address enters only as a keyed hash.
    /// </summary>
    public Task<bool> AllowFromAsync(HttpContext context, string purpose, int limit, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(context);
        var address = Convert.ToHexStringLower(HMACSHA256.HashData(salt, AddressPart(context.Connection.RemoteIpAddress)));
        return AllowAsync(purpose + ":" + address, limit, window, context.RequestAborted);
    }

    /// <summary>The part of an address that counts: four bytes for IPv4 (also when mapped into IPv6), the first eight for IPv6.</summary>
    public static byte[] AddressPart(System.Net.IPAddress? address)
    {
        if (address is null)
        {
            return [];
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        return bytes.Length == 16 ? bytes[..8] : bytes;
    }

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
