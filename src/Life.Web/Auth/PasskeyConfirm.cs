using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;

namespace Life.Web.Auth;

/// <summary>
/// A fresh passkey of the person already signed in: before the vault opens and before sign-in changes.
/// The ceremony remembers whose session asked; the answer must come from a passkey of that same person, with user verification.
/// </summary>
public static class PasskeyConfirm
{
    public static async Task<IResult> OptionsAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys, CeremonyStore ceremonies)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(passkeys);
        ArgumentNullException.ThrowIfNull(ceremonies);
        if (await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false) is null)
        {
            return Results.BadRequest();
        }

        var options = await passkeys.MakeRequestOptionsAsync(null, context).ConfigureAwait(false);
        var cookie = await ceremonies.BeginAsync(new Ceremony("get", options.AssertionState ?? "", UserId(context), null), context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Append(CeremonyStore.CookieName, cookie, PasskeyEndpoints.CeremonyCookie);
        return Results.Text(options.RequestOptionsJson, "application/json");
    }

    /// <summary>True when the answer is a verified passkey of the person of this session. The passkey's counter is kept.</summary>
    public static async Task<bool> VerifyAsync(HttpContext context, IAntiforgery antiforgery, SiteAddress site, IPasskeyHandler<LifeUser> passkeys, CeremonyStore ceremonies, PasskeyStore store)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(passkeys);
        ArgumentNullException.ThrowIfNull(ceremonies);
        ArgumentNullException.ThrowIfNull(store);
        var body = await PasskeyEndpoints.ReadGuardedAsync(context, antiforgery, site).ConfigureAwait(false);
        var ceremony = body is null ? null : await ceremonies.TakeAsync(context.Request.Cookies[CeremonyStore.CookieName], "get", context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Delete(CeremonyStore.CookieName, PasskeyEndpoints.CeremonyCookie);
        if (body is null || ceremony is null || ceremony.PendingUserId != UserId(context))
        {
            return false;
        }

        var assertion = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = context, CredentialJson = body, AssertionState = ceremony.State }).ConfigureAwait(false);
        if (!assertion.Succeeded || !assertion.Passkey.IsUserVerified || assertion.User.Id != UserId(context))
        {
            return false;
        }

        await store.AddOrUpdatePasskeyAsync(assertion.User, assertion.Passkey, context.RequestAborted).ConfigureAwait(false);
        return true;
    }

    private static Guid UserId(HttpContext context) => context.Features.GetRequiredFeature<CurrentUser>().Id;
}
