using Life.Web.Auth;
using Life.Web.Whoop;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// Sends the person to WHOOP. A plain link, because the page rule allows forms only to send to Life itself.
/// Without a session this page is never reached: the strict cookie stays home on a link from another site.
/// </summary>
public sealed class WhoopStartModel(WhoopRepository whoop) : PageModel
{
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
        => await whoop.StartAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, cancellationToken).ConfigureAwait(false) is { } address
            ? Redirect(address)
            : RedirectToPage("/Body");
}
