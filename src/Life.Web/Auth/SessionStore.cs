using System.Security.Cryptography;
using Dapper;
using Life.Web.Data;
using Microsoft.AspNetCore.WebUtilities;

namespace Life.Web.Auth;

/// <summary>
/// Sessions: 32 random bytes in the cookie, only their SHA-256 in the database.
/// Seven days after signing in, however often it is used (Peter, 24.12.2026; the EB standard says two and twelve hours).
/// </summary>
public sealed class SessionStore(Database database, TimeProvider clock)
{
    public const string CookieName = "__Host-life-session";
    public static readonly TimeSpan IdleLimit = TimeSpan.FromDays(7);
    public static readonly TimeSpan TotalLimit = TimeSpan.FromDays(7);

    public async Task<string> StartAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = clock.GetUtcNow();
        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into sessions (user_id, token_hash, created_at, last_seen_at) values (@UserId, @TokenHash, @Now, @Now)",
            new { UserId = userId, TokenHash = Hash(token), Now = now }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return token;
    }

    /// <summary>Returns the person behind a valid session and moves its idle clock. Expired sessions are removed.</summary>
    public async Task<Guid?> ValidateAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token) || token.Length != 43)
        {
            return null;
        }

        var hash = Hash(token);
        var now = clock.GetUtcNow();
        return await database.AsSessionAsync<Guid?>(Convert.ToHexStringLower(hash), async (connection, transaction) =>
        {
            var session = await connection.QuerySingleOrDefaultAsync<SessionRow>(new CommandDefinition(
                "select user_id as UserId, created_at as CreatedAt, last_seen_at as LastSeenAt from sessions where token_hash = @TokenHash for update",
                new { TokenHash = hash }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (session is null)
            {
                return null;
            }

            if (now - session.LastSeenAt > IdleLimit || now - session.CreatedAt > TotalLimit)
            {
                await connection.ExecuteAsync(new CommandDefinition("delete from sessions where token_hash = @TokenHash",
                    new { TokenHash = hash }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                return null;
            }

            await connection.ExecuteAsync(new CommandDefinition("update sessions set last_seen_at = @Now where token_hash = @TokenHash",
                new { TokenHash = hash, Now = now }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return session.UserId;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task EndAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token) || token.Length != 43)
        {
            return;
        }

        var hash = Hash(token);
        await database.AsSessionAsync(Convert.ToHexStringLower(hash), (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from sessions where token_hash = @TokenHash", new { TokenHash = hash }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cookie per standard: __Host- prefix, Secure, HttpOnly, SameSite=Strict, Path=/, no domain.</summary>
    public static CookieOptions CookieOptions => new() { Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TotalLimit, IsEssential = true };

    private static byte[] Hash(string token) => SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(token));

    private sealed record SessionRow(Guid UserId, DateTime CreatedAt, DateTime LastSeenAt);
}
