using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Life.Web.Data;
using Life.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Today shows three things: the date, the person's own list and one quiet line for what is done.</summary>
public sealed class IndexModel(TodayRepository today, BerlinClock clock) : PageModel
{
    public string TodayLine { get; private set; } = "";

    public IReadOnlyList<TodayItem> Open { get; private set; } = [];

    public IReadOnlyList<TodayItem> Done { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        TodayLine = clock.TodayLine;
        Open = await today.OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        Done = await today.DoneSinceAsync(userId, clock.DayStart, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IActionResult> OnPostDoneAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        await today.MarkDoneAsync(userId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }
}
