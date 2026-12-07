using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Shows the code generator once, until its first code was used. After that the secret never appears again.</summary>
public sealed class AuthenticatorModel(TotpLogin totp) : PageModel
{
    public string? Link { get; private set; }

    public string? Key { get; private set; }

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => await LoadAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostAsync(string? code, CancellationToken cancellationToken)
    {
        if (await totp.UseAsync(UserId, code?.Trim(), cancellationToken).ConfigureAwait(false))
        {
            return Redirect("/authenticator");
        }

        Message = "Der Code passt nicht. Nimm den, der gerade in der App steht.";
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var secret = await totp.UnusedSecretAsync(UserId, cancellationToken).ConfigureAwait(false);
        if (secret is not null)
        {
            Link = Totp.Link(secret, "Life");
            Key = Regex.Replace(Totp.Base32(secret), ".{4}(?!$)", "$0 ");
        }
    }
}
