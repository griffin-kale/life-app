using Life.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

public sealed class LoginModel(MailLogin mailLogin, TotpLogin totp, SetupState setup, SessionStore sessions) : PageModel
{
    public bool MailAvailable => mailLogin.Available;

    /// <summary>The code field shows once Life is set up; whether the person has a generator stays unsaid.</summary>
    public bool CodeAvailable { get; private set; }

    public string? Message { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
        => CodeAvailable = await setup.IsClaimedAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostTotpAsync(string? code, CancellationToken cancellationToken)
    {
        var userId = await totp.SignInAsync(HttpContext, code?.Trim(), cancellationToken).ConfigureAwait(false);
        if (userId is null)
        {
            CodeAvailable = true;
            Message = "Der Code passt nicht. Nimm den, der gerade in der App steht. Nach fünf Versuchen warte eine Viertelstunde.";
            return Page();
        }

        var token = await sessions.StartAsync(userId.Value, cancellationToken).ConfigureAwait(false);
        Response.Cookies.Append(SessionStore.CookieName, token, SessionStore.CookieOptions);
        return Redirect("/");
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
