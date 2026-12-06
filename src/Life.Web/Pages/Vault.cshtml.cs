using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// The vault: an empty shell. All crypto and every view run in vault.js, because the content key must never reach the server.
/// No menu entry; Leben opens it with a long press on the title. The page is never cached.
/// </summary>
public sealed class VaultModel : PageModel
{
    public void OnGet()
    {
        Response.Headers.CacheControl = "no-store, max-age=0";
        Response.Headers.Pragma = "no-cache";
    }
}
