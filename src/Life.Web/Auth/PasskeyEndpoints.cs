using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Life.Web.Configuration;
using Life.Web.Data;
using Life.Web.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Life.Web.Auth;

/// <summary>Where the app lives. The origin is fixed in configuration, never taken from the request.</summary>
public sealed record SiteAddress(string Domain)
{
    public string Origin { get; private init; } = "https://" + Domain;

    /// <summary>
    /// The address from configuration. Only for the browser run on a developer machine or in CI: in Development,
    /// with the domain "localhost", an origin with a port like https://localhost:5443 may stand in.
    /// Anywhere else the setting is refused.
    /// </summary>
    public static SiteAddress Create(string domain, bool isDevelopment, string? developmentOrigin)
    {
        if (string.IsNullOrWhiteSpace(developmentOrigin))
        {
            return new SiteAddress(domain);
        }

        if (!isDevelopment || domain != "localhost" || !System.Text.RegularExpressions.Regex.IsMatch(developmentOrigin, @"^https?://localhost(:[0-9]{2,5})?$"))
        {
            throw new InvalidOperationException("Setting not allowed here: Life:DevelopmentOrigin");
        }

        return new SiteAddress(domain) { Origin = developmentOrigin };
    }
}

/// <summary>
/// The four JSON endpoints passkeys need. Each checks origin, content type, size and CSRF token first.
/// Answers never say why something was refused.
/// </summary>
public static class PasskeyEndpoints
{
    private const int MaxBodyBytes = 16 * 1024;

    /// <summary>Sign-in attempts per address and window. Enough for a person who mistypes, too few to try much.</summary>
    public const int LoginAttempts = 20;

    public static readonly TimeSpan LoginWindow = TimeSpan.FromMinutes(15);

    public static void MapPasskeyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/setup/options", SetupOptionsAsync);
        app.MapPost("/setup/finish", SetupFinishAsync);
        app.MapPost("/login/options", LoginOptionsAsync);
        app.MapPost("/login/finish", LoginFinishAsync);
    }

    private static async Task<IResult> SetupOptionsAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, SecretFiles secrets, RateLimiter limiter,
        SetupState setup, IPasskeyHandler<LifeUser> passkeys, CeremonyStore ceremonies)
    {
        var body = await ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        if (body is null)
        {
            return Results.BadRequest();
        }

        if (!await limiter.AllowAsync("setup", 5, TimeSpan.FromMinutes(15), context.RequestAborted).ConfigureAwait(false))
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        if (await setup.IsClaimedAsync(context.RequestAborted).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        string? code;
        string? displayName;
        try
        {
            using var json = JsonDocument.Parse(body);
            code = json.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            displayName = json.RootElement.TryGetProperty("displayName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()?.Trim() : null;
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (!Enrollment.CodeMatches(code, secrets) || string.IsNullOrEmpty(displayName) || displayName.Length > 80)
        {
            return Results.BadRequest();
        }

        var userId = Guid.NewGuid();
        var options = await passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity { Id = userId.ToString("D"), Name = displayName, DisplayName = displayName }, context).ConfigureAwait(false);
        var cookie = await ceremonies.BeginAsync(new Ceremony("create", options.AttestationState ?? "", userId, displayName), context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Append(CeremonyStore.CookieName, cookie, CeremonyCookie);
        return Results.Text(options.CreationOptionsJson, "application/json");
    }

    private static async Task<IResult> SetupFinishAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys,
        CeremonyStore ceremonies, Database database, SessionStore sessions, TimeProvider clock)
    {
        var body = await ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        var ceremony = body is null ? null : await ceremonies.TakeAsync(context.Request.Cookies[CeremonyStore.CookieName], "create", context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Delete(CeremonyStore.CookieName, CeremonyCookie);
        if (body is null || ceremony?.PendingUserId is not { } userId || ceremony.PendingDisplayName is not { } displayName)
        {
            return Results.BadRequest();
        }

        var attestation = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext { HttpContext = context, CredentialJson = body, AttestationState = ceremony.State }).ConfigureAwait(false);
        if (!attestation.Succeeded || !attestation.Passkey.IsUserVerified)
        {
            return Results.BadRequest();
        }

        // Claiming the setup, the person and the passkey happen in one transaction. Only the first wins.
        var created = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            if (!await Enrollment.ClaimAsync(connection, transaction, userId, displayName, null, clock.GetUtcNow(), context.RequestAborted).ConfigureAwait(false))
            {
                return false;
            }

            await PasskeyStore.SaveAsync(connection, transaction, userId, attestation.Passkey, context.RequestAborted).ConfigureAwait(false);
            return true;
        }, context.RequestAborted).ConfigureAwait(false);
        if (!created)
        {
            return Results.NotFound();
        }

        var token = await sessions.StartAsync(userId, context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Append(SessionStore.CookieName, token, SessionStore.CookieOptions);
        return Results.Json(new { ok = true });
    }

    private static async Task<IResult> LoginOptionsAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys, CeremonyStore ceremonies,
        RateLimiter limiter)
    {
        if (await ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false) is null)
        {
            return Results.BadRequest();
        }

        if (!await limiter.AllowFromAsync(context, "login-options", LoginAttempts, LoginWindow).ConfigureAwait(false))
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        var options = await passkeys.MakeRequestOptionsAsync(null, context).ConfigureAwait(false);
        var cookie = await ceremonies.BeginAsync(new Ceremony("get", options.AssertionState ?? "", null, null), context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Append(CeremonyStore.CookieName, cookie, CeremonyCookie);
        return Results.Text(options.RequestOptionsJson, "application/json");
    }

    private static async Task<IResult> LoginFinishAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys,
        CeremonyStore ceremonies, PasskeyStore store, SessionStore sessions, RateLimiter limiter)
    {
        var body = await ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        if (body is not null && !await limiter.AllowFromAsync(context, "login-finish", LoginAttempts, LoginWindow).ConfigureAwait(false))
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        var ceremony = body is null ? null : await ceremonies.TakeAsync(context.Request.Cookies[CeremonyStore.CookieName], "get", context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Delete(CeremonyStore.CookieName, CeremonyCookie);
        if (body is null || ceremony is null)
        {
            return Results.BadRequest();
        }

        var assertion = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = context, CredentialJson = body, AssertionState = ceremony.State }).ConfigureAwait(false);
        if (!assertion.Succeeded || !assertion.Passkey.IsUserVerified)
        {
            return Results.BadRequest();
        }

        await store.AddOrUpdatePasskeyAsync(assertion.User, assertion.Passkey, context.RequestAborted).ConfigureAwait(false);
        var token = await sessions.StartAsync(assertion.User.Id, context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Append(SessionStore.CookieName, token, SessionStore.CookieOptions);
        return Results.Json(new { ok = true });
    }

    internal static CookieOptions CeremonyCookie => new() { Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = CeremonyStore.Lifetime, IsEssential = true };

    /// <summary>Returns the body only when origin, content type, size and CSRF token are right. Otherwise null.</summary>
    internal static async Task<string?> ReadGuardedAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site)
    {
        var request = context.Request;
        if (!string.Equals(request.Headers.Origin.ToString(), site.Origin, StringComparison.Ordinal)
            || request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true
            || request.ContentLength is null or > MaxBodyBytes)
        {
            return null;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException)
        {
            return null;
        }

        var buffer = new byte[(int)request.ContentLength.Value];
        await request.Body.ReadExactlyAsync(buffer, context.RequestAborted).ConfigureAwait(false);
        return Encoding.UTF8.GetString(buffer);
    }
}

/// <summary>Whether the first person has been enrolled.</summary>
public sealed class SetupState(Database database)
{
    public Task<bool> IsClaimedAsync(CancellationToken cancellationToken = default)
        => database.InContextAsync([(DbContextKey.Setup, "read")], (connection, transaction) => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "select claimed_at is not null from setup_state", transaction: transaction, cancellationToken: cancellationToken)), cancellationToken);
}

/// <summary>Enrolling the first person, with a passkey or with an address for codes by mail. Only the first claim wins.</summary>
public static class Enrollment
{
    public static bool CodeMatches(string? code, SecretFiles secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(code ?? "")), SHA256.HashData(Encoding.UTF8.GetBytes(secrets.EnrollmentCode)));
    }

    /// <summary>Claims the setup and creates the person in the caller's transaction. False when someone was first.</summary>
    public static async Task<bool> ClaimAsync(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction, Guid userId, string displayName, string? normalizedEmail,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(displayName);
        var claimed = await connection.ExecuteAsync(new CommandDefinition("update setup_state set claimed_at = @Now, owner_id = @UserId where claimed_at is null",
            new { Now = now, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (claimed != 1)
        {
            return false;
        }

        await connection.ExecuteAsync(new CommandDefinition("insert into users (id, display_name, email, email_lookup) values (@Id, @DisplayName, @Email, @Lookup)",
            new { Id = userId, DisplayName = displayName, Email = normalizedEmail, Lookup = normalizedEmail is null ? null : MailLogin.Lookup(normalizedEmail) },
            transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        // Claude must never learn who this is about: the full name and each of its words become placeholders.
        foreach (var name in displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Append(displayName).Where(n => n.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "insert into protected_names (user_id, name, kind, origin) values (@UserId, @Name, 'person', 'self') on conflict (user_id, name) do nothing",
                new { UserId = userId, Name = name }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        return true;
    }
}
