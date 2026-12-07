using Life.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Enrols the first person once. After that this page does not exist any more.</summary>
public sealed class SetupModel(SetupState setup) : PageModel
{
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
        => await setup.IsClaimedAsync(cancellationToken).ConfigureAwait(false) ? NotFound() : Page();

    public IActionResult OnPost() => RedirectToPage("/Setup");
}
