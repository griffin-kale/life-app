using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Life.Web.Data;
using Life.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Today shows three things: the date, the person's own list and one quiet line for what is done.</summary>
public sealed class IndexModel(TodayRepository today, Life.Web.Items.PileSorter piles, Life.Web.Projects.FocusRepository focus, BerlinClock clock) : PageModel
{
    public string TodayLine { get; private set; } = "";

    public IReadOnlyList<TodayItem> Open { get; private set; } = [];

    public IReadOnlyList<TodayItem> Done { get; private set; } = [];

    /// <summary>The task the stopwatch runs for, if it stands on Today.</summary>
    public Guid? RunningItemId { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        // The first look of the day asks for one fresh sort run. Today's own list is not touched by it.
        await piles.RequestAsync(userId, Life.Web.Items.SortMode.Day, cancellationToken).ConfigureAwait(false);
        TodayLine = clock.TodayLine;
        Open = await today.OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        RunningItemId = (await focus.RunningAsync(userId, cancellationToken).ConfigureAwait(false))?.ItemId;
        Done = await today.DoneSinceAsync(userId, clock.DayStart, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IActionResult> OnPostDoneAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        await today.MarkDoneAsync(userId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }
}
