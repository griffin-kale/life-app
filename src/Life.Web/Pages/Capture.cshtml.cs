using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Life.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

public sealed class CaptureModel(TodayRepository today) : PageModel
{
    public bool Rejected { get; private set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync([FromForm] string? text, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        if (await today.AddAsync(userId, text, cancellationToken).ConfigureAwait(false))
        {
            return RedirectToPage("/Index");
        }

        Rejected = true;
        return Page();
    }
}
