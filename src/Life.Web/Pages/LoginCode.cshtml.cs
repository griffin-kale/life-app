using Life.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The second step of the sign-in by mail. Works only in the browser that asked for the code.</summary>
public sealed class LoginCodeModel(MailLogin mailLogin, SessionStore sessions) : PageModel
{
    public string? Message { get; private set; }

    public IActionResult OnGet() => Request.Cookies.ContainsKey(MailLogin.CookieName) ? Page() : Redirect("/login");

    public async Task<IActionResult> OnPostAsync(string? code, CancellationToken cancellationToken)
    {
        var userId = await mailLogin.VerifyAsync(Request.Cookies[MailLogin.CookieName], code?.Trim(), cancellationToken).ConfigureAwait(false);
        if (userId is null)
        {
            Message = "Der Code stimmt nicht oder ist abgelaufen. Nach fünf Versuchen brauchst du einen neuen.";
            return Page();
        }

        Response.Cookies.Delete(MailLogin.CookieName, MailLogin.CookieOptions);
        var token = await sessions.StartAsync(userId.Value, cancellationToken).ConfigureAwait(false);
        Response.Cookies.Append(SessionStore.CookieName, token, SessionStore.CookieOptions);
        return Redirect("/");
    }
}
