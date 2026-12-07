using Dapper;
using Life.Web.Configuration;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Auth;

/// <summary>
/// Sign-in with a code from an authenticator app (Peter, 7.12.2026). Life has one person, so the code belongs to the one who
/// set Life up. Each code works once; five tries per visitor address and 30 in all per 15 minutes keep guessing hopeless.
/// </summary>
public sealed class TotpLogin(Database database, SecretFiles secrets, RateLimiter limiter, TimeProvider clock)
{
    /// <summary>How long after its creation the secret may be shown, and only until its first use.</summary>
    public static readonly TimeSpan ShowWindow = TimeSpan.FromMinutes(30);

    public async Task<Guid?> SignInAsync(HttpContext context, string? code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!await limiter.AllowFromAsync(context, "totp", 5, TimeSpan.FromMinutes(15)).ConfigureAwait(false)
            || !await limiter.AllowAsync("totp-all", 30, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var owner = await database.InContextAsync([(DbContextKey.Setup, "read")], (connection, transaction) =>
            connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("select owner_id from setup_state where claimed_at is not null",
                transaction: transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return owner is { } id && await UseAsync(id, code, cancellationToken).ConfigureAwait(false) ? id : null;
    }

    /// <summary>Checks a code of this person and uses it up. False for a wrong, old or already used code.</summary>
    public Task<bool> UseAsync(Guid userId, string? code, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var row = await connection.QuerySingleOrDefaultAsync<(byte[]? Secret, long? LastStep)>(new CommandDefinition(
                "select totp_secret, totp_last_step from users where id = @Id for update", new { Id = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (row.Secret is null || Totp.Match(Totp.Open(row.Secret, secrets.EnrollmentCode), code, clock.GetUtcNow()) is not { } step || step <= (row.LastStep ?? long.MinValue))
            {
                return false;
            }

            await connection.ExecuteAsync(new CommandDefinition("update users set totp_last_step = @Step where id = @Id",
                new { Step = step, Id = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Gives the person a new secret. Returns it once, for the link to the authenticator app.</summary>
    public async Task<byte[]> NewSecretAsync(Guid userId, CancellationToken cancellationToken)
    {
        var secret = Totp.NewSecret();
        await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update users set totp_secret = @Secret, totp_last_step = null where id = @Id",
            new { Secret = Totp.Seal(secret, secrets.EnrollmentCode), Id = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return secret;
    }

    /// <summary>The secret for showing, only while it was never used. Null otherwise.</summary>
    public Task<byte[]?> UnusedSecretAsync(Guid userId, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var row = await connection.QuerySingleOrDefaultAsync<(byte[]? Secret, long? LastStep)>(new CommandDefinition(
                "select totp_secret, totp_last_step from users where id = @Id", new { Id = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return row.Secret is not null && row.LastStep is null ? Totp.Open(row.Secret, secrets.EnrollmentCode) : null;
        }, cancellationToken);
}
