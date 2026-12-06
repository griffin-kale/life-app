using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Life.Web.Auth;
using Life.Web.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;

namespace Life.Web.Settings;

/// <summary>
/// settings.js: confirm with a passkey, then add another passkey for the person signed in.
/// Adding needs a confirmation of this session from the last five minutes; a stolen session alone cannot add a key.
/// </summary>
public static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/confirm/options", PasskeyConfirm.OptionsAsync);
        app.MapPost("/confirm/finish", ConfirmFinishAsync);
        app.MapPost("/passkeys/add/options", AddOptionsAsync);
        app.MapPost("/passkeys/add/finish", AddFinishAsync);
    }

    private static Guid UserId(HttpContext context) => context.Features.GetRequiredFeature<CurrentUser>().Id;

    internal static string SessionHash(HttpContext context)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(context.Request.Cookies[SessionStore.CookieName] ?? "")));

    private static async Task<IResult> ConfirmFinishAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys,
        CeremonyStore ceremonies, PasskeyStore store, SettingsRepository settings)
    {
        if (!await PasskeyConfirm.VerifyAsync(context, antiforgery, site, passkeys, ceremonies, store).ConfigureAwait(false))
        {
            return Results.BadRequest();
        }

        await settings.ConfirmAsync(SessionHash(context), context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new { ok = true });
    }

    private static async Task<IResult> AddOptionsAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys,
        CeremonyStore ceremonies, SettingsRepository settings, Database database)
    {
        var body = await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        if (body is null || !await settings.IsConfirmedAsync(SessionHash(context), context.RequestAborted).ConfigureAwait(false))
        {
            return Results.BadRequest();
        }

        string? name;
        try
        {
            using var json = JsonDocument.Parse(body);
            name = json.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()?.Trim() : null;
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (name is { Length: > 40 } || name?.Any(char.IsControl) == true)
        {
            return Results.BadRequest();
        }

        var userId = UserId(context);
        var displayName = await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<string>(new CommandDefinition(
            "select display_name from users where id = @UserId", new { UserId = userId }, transaction, cancellationToken: context.RequestAborted)), context.RequestAborted).ConfigureAwait(false) ?? "Life";
        var options = await passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity { Id = userId.ToString("D"), Name = displayName, DisplayName = displayName }, context).ConfigureAwait(false);
        var cookie = await ceremonies.BeginAsync(new Ceremony("add", options.AttestationState ?? "", userId, string.IsNullOrEmpty(name) ? null : name), context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Append(CeremonyStore.CookieName, cookie, PasskeyEndpoints.CeremonyCookie);
        return Results.Text(options.CreationOptionsJson, "application/json");
    }

    private static async Task<IResult> AddFinishAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys,
        CeremonyStore ceremonies, SettingsRepository settings, Database database)
    {
        var body = await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        var ceremony = body is null ? null : await ceremonies.TakeAsync(context.Request.Cookies[CeremonyStore.CookieName], "add", context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Delete(CeremonyStore.CookieName, PasskeyEndpoints.CeremonyCookie);
        var userId = UserId(context);
        if (body is null || ceremony?.PendingUserId != userId || !await settings.IsConfirmedAsync(SessionHash(context), context.RequestAborted).ConfigureAwait(false))
        {
            return Results.BadRequest();
        }

        var attestation = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext { HttpContext = context, CredentialJson = body, AttestationState = ceremony.State }).ConfigureAwait(false);
        if (!attestation.Succeeded || !attestation.Passkey.IsUserVerified)
        {
            return Results.BadRequest();
        }

        attestation.Passkey.Name = ceremony.PendingDisplayName;
        // A credential that belongs to someone else stays theirs: the upsert only touches rows of the same person.
        try
        {
            var saved = await database.AsUserAsync(userId, (connection, transaction) => PasskeyStore.SaveAsync(connection, transaction, userId, attestation.Passkey, context.RequestAborted), context.RequestAborted).ConfigureAwait(false);
            return saved == 1 ? Results.Json(new { ok = true }) : Results.BadRequest();
        }
        catch (Npgsql.PostgresException error) when (error.SqlState is Npgsql.PostgresErrorCodes.UniqueViolation or Npgsql.PostgresErrorCodes.InsufficientPrivilege)
        {
            return Results.BadRequest();
        }
    }
}
