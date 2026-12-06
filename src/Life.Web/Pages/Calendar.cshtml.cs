using Life.Web.Auth;
using Life.Web.Calendar;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The calendar: today between 8 and 19 o'clock with free gaps, which calendars count and as what.</summary>
public sealed class CalendarModel(CalendarRepository calendar) : PageModel
{
    public CalendarStatus Status { get; private set; } = null!;

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => Status = await calendar.StatusAsync(UserId, cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostSyncAsync(CancellationToken cancellationToken)
    {
        Message = await calendar.SyncAsync(UserId, cancellationToken).ConfigureAwait(false);
        if (Message is null)
        {
            return RedirectToPage("/Calendar");
        }

        Status = await calendar.StatusAsync(UserId, cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostShownAsync([FromForm] string? href, [FromForm] bool shown, CancellationToken cancellationToken)
    {
        await calendar.SetShownAsync(UserId, href, shown, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Calendar");
    }

    public async Task<IActionResult> OnPostKindAsync([FromForm] string? href, [FromForm] string? kind, CancellationToken cancellationToken)
    {
        await calendar.SetKindAsync(UserId, href, kind, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Calendar");
    }
}
