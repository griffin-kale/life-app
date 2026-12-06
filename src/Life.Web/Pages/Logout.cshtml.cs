using Life.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Signing out only by POST with CSRF token. The target afterwards is fixed.</summary>
public sealed class LogoutModel(SessionStore sessions) : PageModel
{
    public IActionResult OnGet() => RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        await sessions.EndAsync(Request.Cookies[SessionStore.CookieName], cancellationToken).ConfigureAwait(false);
        Response.Cookies.Delete(SessionStore.CookieName, SessionStore.CookieOptions);
        return RedirectToPage("/Login");
    }
}
