using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Life.Web.Configuration;
using Life.Web.Data;
using Life.Web.Mail;
using Life.Web.Security;

namespace Life.Web.Auth;

/// <summary>
/// Sign-in with a code by mail, next to the passkey (Peter, 7.12.2026). As in the EB standard: 8 digits, 10 minutes,
/// 5 attempts, once. The database holds only an HMAC of flow token and code with a server key; the flow token lives in
/// a cookie of the browser that asked. Known and unknown addresses get the same answer.
/// </summary>
public sealed partial class MailLogin(Database database, SecretFiles secrets, IMailSender mail, RateLimiter limiter, TimeProvider clock, ILogger<MailLogin> log)
{
    public const string CookieName = "__Host-life-login";
    public const int MaxAttempts = 5;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public static CookieOptions CookieOptions => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        MaxAge = Lifetime,
        IsEssential = true,
    };

    public bool Available => mail.Available;

    /// <summary>The address in the one form that is stored and compared: trimmed, lower case. Null when it is no address.</summary>
    public static string? Normalize(string? email)
    {
        var value = email?.Trim().ToLowerInvariant();
        return value is { Length: >= 3 and <= 254 } && AddressShape().IsMatch(value) ? value : null;
    }

    /// <summary>How the database finds an address before the person is known.</summary>
    public static byte[] Lookup(string normalizedEmail) => SHA256.HashData(Encoding.UTF8.GetBytes(normalizedEmail));

    /// <summary>
    /// Starts a sign-in. Always returns a new flow token for the cookie, whether the address is known or not,
    /// whether a limit was hit or the mail failed: the answer never tells which.
    /// </summary>
    public async Task<string> RequestAsync(HttpContext context, string? email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var token = RandomNumberGenerator.GetBytes(32);
        var normalized = Normalize(email);
        if (normalized is null || !mail.Available)
        {
            return Encode(token);
        }

        var lookup = Convert.ToHexStringLower(Lookup(normalized));
        if (!await limiter.AllowFromAsync(context, "mail-code", 10, TimeSpan.FromMinutes(15)).ConfigureAwait(false)
            || !await limiter.AllowAsync("mail-code-to:" + lookup, 5, TimeSpan.FromHours(1), cancellationToken).ConfigureAwait(false))
        {
            return Encode(token);
        }

        var userId = await database.InContextAsync([(DbContextKey.LoginEmail, lookup)], (connection, transaction) =>
            connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("select id from users where email_lookup = @Lookup",
                new { Lookup = Lookup(normalized) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        if (userId is null)
        {
            return Encode(token);
        }

        await SendCodeAsync(userId.Value, normalized, token, "login", cancellationToken).ConfigureAwait(false);
        return Encode(token);
    }

    /// <summary>Checks a code. Returns the person on success; every attempt counts, a code works once.</summary>
    public async Task<Guid?> VerifyAsync(string? flowToken, string? code, CancellationToken cancellationToken)
    {
        var token = Decode(flowToken);
        if (token is null || code is null || !CodeShape().IsMatch(code))
        {
            return null;
        }

        var expected = CodeHash(token, code);
        return await database.InContextAsync([(DbContextKey.LoginFlow, Convert.ToHexStringLower(SHA256.HashData(token)))], async (connection, transaction) =>
        {
            var row = await connection.QuerySingleOrDefaultAsync<(Guid UserId, byte[] CodeHash, DateTime ExpiresAt, short Attempts, DateTime? UsedAt)>(new CommandDefinition("""
                select user_id, code_hash, expires_at, attempts, used_at from login_codes
                where flow_hash = @Flow and purpose = 'login' for update
                """, new { Flow = SHA256.HashData(token) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (row.UserId == Guid.Empty || row.UsedAt is not null || row.Attempts >= MaxAttempts || row.ExpiresAt <= clock.GetUtcNow().UtcDateTime)
            {
                return (Guid?)null;
            }

            var matches = CryptographicOperations.FixedTimeEquals(row.CodeHash, expected);
            await connection.ExecuteAsync(new CommandDefinition(
                "update login_codes set attempts = attempts + 1, used_at = case when @Matches then @Now else used_at end where flow_hash = @Flow",
                new { Matches = matches, Now = clock.GetUtcNow(), Flow = SHA256.HashData(token) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return matches ? row.UserId : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendCodeAsync(Guid userId, string email, byte[] token, string purpose, CancellationToken cancellationToken)
    {
        var code = RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8", CultureInfo.InvariantCulture);
        await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            // Only the newest code of a person counts.
            await connection.ExecuteAsync(new CommandDefinition("delete from login_codes where user_id = @UserId and purpose = @Purpose and used_at is null",
                new { UserId = userId, Purpose = purpose }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return await connection.ExecuteAsync(new CommandDefinition("""
                insert into login_codes (flow_hash, user_id, purpose, code_hash, expires_at) values (@Flow, @UserId, @Purpose, @CodeHash, @ExpiresAt)
                """, new { Flow = SHA256.HashData(token), UserId = userId, Purpose = purpose, CodeHash = CodeHash(token, code), ExpiresAt = clock.GetUtcNow() + Lifetime },
                transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        try
        {
            await mail.SendAsync(email, $"Dein Code für Life: {code}",
                $"Dein Code: {code}\n\nEr gilt 10 Minuten und nur in dem Browser, in dem du ihn angefordert hast.\n" +
                "Hast du keinen Code angefordert, lösch diese Mail einfach. Ohne den Code kommt niemand hinein.\n", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            LogMailFailed(log, failure.GetType().Name);
        }
    }

    private byte[] CodeHash(byte[] token, string code)
    {
        // The server key comes from the enrolment code, a secret that never leaves the server.
        var key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secrets.EnrollmentCode), "life-mail-login"u8.ToArray());
        byte[] input = [.. token, .. Encoding.ASCII.GetBytes(code)];
        return HMACSHA256.HashData(key, input);
    }

    private static string Encode(byte[] token) => Convert.ToBase64String(token).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? Decode(string? token)
    {
        if (token is not { Length: 43 } || !TokenShape().IsMatch(token))
        {
            return null;
        }

        return Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/') + "=");
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$")]
    private static partial System.Text.RegularExpressions.Regex AddressShape();

    [System.Text.RegularExpressions.GeneratedRegex("^[0-9]{8}$")]
    private static partial System.Text.RegularExpressions.Regex CodeShape();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial System.Text.RegularExpressions.Regex TokenShape();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in mail failed: {Kind}")]
    private static partial void LogMailFailed(ILogger logger, string kind);
}
