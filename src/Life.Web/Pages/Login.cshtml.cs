using Life.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

public sealed class LoginModel(MailLogin mailLogin) : PageModel
{
    public bool MailAvailable => mailLogin.Available;

    public void OnGet()
    {
    }

    /// <summary>Without JavaScript the passkey form lands here. Signing in with a passkey needs the browser's passkey API.</summary>
    public IActionResult OnPost() => RedirectToPage("/Login");

    /// <summary>Asks for a code. The answer is the same for every address: the code page.</summary>
    public async Task<IActionResult> OnPostMailAsync(string? email, CancellationToken cancellationToken)
    {
        if (!mailLogin.Available)
        {
            return RedirectToPage("/Login");
        }

        var token = await mailLogin.RequestAsync(HttpContext, email, cancellationToken).ConfigureAwait(false);
        Response.Cookies.Append(MailLogin.CookieName, token, MailLogin.CookieOptions);
        return Redirect("/login/code");
    }
}
