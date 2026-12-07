using Life.Web.Auth;
using Life.Web.Configuration;
using Life.Web.Data;
using Life.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Enrols the first person once, with a passkey or with an address for codes by mail. After that this page does not exist any more.</summary>
public sealed class SetupModel(SetupState setup, MailLogin mailLogin, TotpLogin totp, SecretFiles secrets, RateLimiter limiter, Database database, SessionStore sessions, TimeProvider clock) : PageModel
{
    public bool MailAvailable => mailLogin.Available;

    public string? Message { get; private set; }

    public string? CodeMessage { get; private set; }

    /// <summary>Enrols without passkey and mail: the enrolment code is the proof. Then the code generator for future sign-ins.</summary>
    public async Task<IActionResult> OnPostCodeAsync(string? code, string? displayName, CancellationToken cancellationToken)
    {
        if (await setup.IsClaimedAsync(cancellationToken).ConfigureAwait(false))
        {
            return NotFound();
        }

        if (!await limiter.AllowAsync("setup", 5, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false))
        {
            CodeMessage = "Zu viele Versuche. Warte eine Viertelstunde.";
            return Page();
        }

        var name = displayName?.Trim();
        if (!Enrollment.CodeMatches(code, secrets) || string.IsNullOrEmpty(name) || name.Length > 80)
        {
            CodeMessage = "Code oder Name stimmen nicht.";
            return Page();
        }

        var userId = Guid.NewGuid();
        var created = await database.AsUserAsync(userId,
            (connection, transaction) => Enrollment.ClaimAsync(connection, transaction, userId, name, null, clock.GetUtcNow(), cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!created)
        {
            return NotFound();
        }

        await totp.NewSecretAsync(userId, cancellationToken).ConfigureAwait(false);
        var token = await sessions.StartAsync(userId, cancellationToken).ConfigureAwait(false);
        Response.Cookies.Append(SessionStore.CookieName, token, SessionStore.CookieOptions);
        return Redirect("/authenticator");
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
        => await setup.IsClaimedAsync(cancellationToken).ConfigureAwait(false) ? NotFound() : Page();

    public IActionResult OnPost() => RedirectToPage("/Setup");

    public async Task<IActionResult> OnPostMailAsync(string? code, string? displayName, string? email, CancellationToken cancellationToken)
    {
        if (!mailLogin.Available || await setup.IsClaimedAsync(cancellationToken).ConfigureAwait(false))
        {
            return NotFound();
        }

        // The same limit as the passkey setup: together at most five tries in 15 minutes.
        if (!await limiter.AllowAsync("setup", 5, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false))
        {
            Message = "Zu viele Versuche. Warte eine Viertelstunde.";
            return Page();
        }

        var name = displayName?.Trim();
        var address = MailLogin.Normalize(email);
        if (!Enrollment.CodeMatches(code, secrets) || string.IsNullOrEmpty(name) || name.Length > 80 || address is null)
        {
            Message = "Code, Name oder Adresse stimmen nicht.";
            return Page();
        }

        var userId = Guid.NewGuid();
        var created = await database.AsUserAsync(userId,
            (connection, transaction) => Enrollment.ClaimAsync(connection, transaction, userId, name, address, clock.GetUtcNow(), cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!created)
        {
            return NotFound();
        }

        var token = await sessions.StartAsync(userId, cancellationToken).ConfigureAwait(false);
        Response.Cookies.Append(SessionStore.CookieName, token, SessionStore.CookieOptions);
        return Redirect("/");
    }
}
