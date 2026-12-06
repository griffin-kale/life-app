using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Life.Web.Auth;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;

namespace Life.Web.Vault;

/// <summary>
/// The vault speaks JSON with vault.js, because all crypto runs in the browser. Every call needs a signed-in session,
/// every call except the passkey confirmation needs the lock of this session open, writes need origin and CSRF token.
/// Answers are never cached.
/// </summary>
public static class VaultEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.Strict };

    public sealed record SetupRequest(string? Salt, int Iterations, string? PassBlock, string? RecoveryBlock);

    public sealed record PassphraseRequest(string? Salt, int Iterations, string? PassBlock);

    public sealed record BlockRequest(string? Block);

    public sealed record ClearRequest(string? Confirm);

    public static void MapVaultEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/vault");
        group.MapPost("/confirm/options", ConfirmOptionsAsync);
        group.MapPost("/confirm/finish", ConfirmFinishAsync);
        group.MapGet("/api/head", HeadAsync);
        group.MapPost("/api/setup", SetupAsync);
        group.MapPost("/api/passphrase", PassphraseAsync);
        group.MapPost("/api/clear", ClearAsync);
        group.MapGet("/api/blocks", BlocksAsync);
        group.MapPost("/api/blocks", AddAsync);
        group.MapPut("/api/blocks/{id:guid}", ChangeAsync);
        group.MapDelete("/api/blocks/{id:guid}", RemoveAsync);
        group.MapPost("/api/answered", AnsweredAsync);
        group.MapPost("/api/close", CloseAsync);
    }

    private static Guid UserId(HttpContext context) => context.Features.GetRequiredFeature<CurrentUser>().Id;

    private static string SessionHash(HttpContext context)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(context.Request.Cookies[SessionStore.CookieName] ?? "")));

    private static void NoStore(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store, max-age=0";
        context.Response.Headers.Pragma = "no-cache";
    }

    private static IResult Closed(HttpContext context)
    {
        NoStore(context);
        return Results.Json(new { error = "Zu. Bitte neu öffnen." }, statusCode: StatusCodes.Status403Forbidden);
    }

    private static async Task<bool> OpenAsync(HttpContext context, VaultRepository vault)
    {
        NoStore(context);
        return await vault.TouchAsync(SessionHash(context), context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// For writes: origin, content type, CSRF token and body size first (a failure is a bad request), then the open lock
    /// (a closed lock is forbidden, so vault.js asks for the passkey again), then the parsed body.
    /// </summary>
    private static async Task<(IResult? Refused, T? Body)> WriteAsync<T>(HttpContext context, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        var raw = await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        if (raw is null)
        {
            NoStore(context);
            return (Results.BadRequest(), default);
        }

        if (!await OpenAsync(context, vault).ConfigureAwait(false))
        {
            return (Closed(context), default);
        }

        try
        {
            var body = JsonSerializer.Deserialize<T>(raw, Json);
            return body is null ? (Results.BadRequest(), default) : (null, body);
        }
        catch (JsonException)
        {
            return (Results.BadRequest(), default);
        }
    }

    private static async Task<IResult> ConfirmOptionsAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys, CeremonyStore ceremonies)
    {
        if (await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false) is null)
        {
            return Results.BadRequest();
        }

        var options = await passkeys.MakeRequestOptionsAsync(null, context).ConfigureAwait(false);
        var cookie = await ceremonies.BeginAsync(new Ceremony("get", options.AssertionState ?? "", UserId(context), null), context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Append(CeremonyStore.CookieName, cookie, PasskeyEndpoints.CeremonyCookie);
        return Results.Text(options.RequestOptionsJson, "application/json");
    }

    /// <summary>A fresh passkey of the same person opens the lock of this session for five minutes.</summary>
    private static async Task<IResult> ConfirmFinishAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys,
        CeremonyStore ceremonies, PasskeyStore store, VaultRepository vault)
    {
        var body = await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        var ceremony = body is null ? null : await ceremonies.TakeAsync(context.Request.Cookies[CeremonyStore.CookieName], "get", context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Delete(CeremonyStore.CookieName, PasskeyEndpoints.CeremonyCookie);
        if (body is null || ceremony is null || ceremony.PendingUserId != UserId(context))
        {
            return Results.BadRequest();
        }

        var assertion = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = context, CredentialJson = body, AssertionState = ceremony.State }).ConfigureAwait(false);
        if (!assertion.Succeeded || !assertion.Passkey.IsUserVerified || assertion.User.Id != UserId(context))
        {
            return Results.BadRequest();
        }

        await store.AddOrUpdatePasskeyAsync(assertion.User, assertion.Passkey, context.RequestAborted).ConfigureAwait(false);
        await vault.OpenAsync(SessionHash(context), context.RequestAborted).ConfigureAwait(false);
        NoStore(context);
        return Results.Json(new { ok = true });
    }

    private static async Task<IResult> HeadAsync(HttpContext context, VaultRepository vault)
    {
        if (!await OpenAsync(context, vault).ConfigureAwait(false))
        {
            return Results.Json(new { open = false });
        }

        var head = await vault.HeadAsync(UserId(context), context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new { open = true, exists = head is not null, head });
    }

    private static async Task<IResult> SetupAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        var (refused, body) = await WriteAsync<SetupRequest>(context, antiforgery, site, vault).ConfigureAwait(false);
        return refused
            ?? (await vault.CreateAsync(UserId(context), new VaultHead(body!.Salt ?? "", body.Iterations, body.PassBlock ?? "", body.RecoveryBlock ?? ""), context.RequestAborted).ConfigureAwait(false)
                ? Results.Json(new { ok = true })
                : Results.BadRequest());
    }

    private static async Task<IResult> PassphraseAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        var (refused, body) = await WriteAsync<PassphraseRequest>(context, antiforgery, site, vault).ConfigureAwait(false);
        return refused
            ?? (await vault.NewPassphraseAsync(UserId(context), body!.Salt, body.Iterations, body.PassBlock, context.RequestAborted).ConfigureAwait(false)
                ? Results.Json(new { ok = true })
                : Results.BadRequest());
    }

    /// <summary>Deletes everything. The browser sends the word the person typed; anything else changes nothing.</summary>
    private static async Task<IResult> ClearAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        var (refused, body) = await WriteAsync<ClearRequest>(context, antiforgery, site, vault).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        if (body!.Confirm != "LÖSCHEN")
        {
            return Results.BadRequest();
        }

        await vault.ClearAsync(UserId(context), context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new { ok = true });
    }

    private static async Task<IResult> BlocksAsync(HttpContext context, VaultRepository vault)
        => !await OpenAsync(context, vault).ConfigureAwait(false)
            ? Closed(context)
            : Results.Json((await vault.BlocksAsync(UserId(context), context.RequestAborted).ConfigureAwait(false))
                .Select(b => new { id = b.Id, block = b.Block, changed = new DateTimeOffset(DateTime.SpecifyKind(b.ChangedAt, DateTimeKind.Utc)) }));

    private static async Task<IResult> AddAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        var (refused, body) = await WriteAsync<BlockRequest>(context, antiforgery, site, vault).ConfigureAwait(false);
        return refused
            ?? (await vault.AddAsync(UserId(context), body!.Block, context.RequestAborted).ConfigureAwait(false) is { } id
                ? Results.Json(new { id })
                : Results.BadRequest());
    }

    private static async Task<IResult> ChangeAsync(HttpContext context, Guid id, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        var (refused, body) = await WriteAsync<BlockRequest>(context, antiforgery, site, vault).ConfigureAwait(false);
        return refused
            ?? (await vault.ChangeAsync(UserId(context), id, body!.Block, context.RequestAborted).ConfigureAwait(false) ? Results.Json(new { ok = true }) : Results.NotFound());
    }

    private static async Task<IResult> RemoveAsync(HttpContext context, Guid id, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        var (refused, _) = await WriteAsync<JsonElement>(context, antiforgery, site, vault).ConfigureAwait(false);
        return refused
            ?? (await vault.RemoveAsync(UserId(context), id, context.RequestAborted).ConfigureAwait(false) ? Results.Json(new { ok = true }) : Results.NotFound());
    }

    private static async Task<IResult> AnsweredAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        var (refused, _) = await WriteAsync<JsonElement>(context, antiforgery, site, vault).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        await vault.AnsweredAsync(UserId(context), context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new { ok = true });
    }

    /// <summary>Closing needs no open lock: leaving the page always closes.</summary>
    private static async Task<IResult> CloseAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, VaultRepository vault)
    {
        if (await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false) is null)
        {
            return Results.BadRequest();
        }

        await vault.CloseAsync(SessionHash(context), context.RequestAborted).ConfigureAwait(false);
        NoStore(context);
        return Results.Json(new { ok = true });
    }
}
