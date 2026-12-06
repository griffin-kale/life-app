using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Life.Web.Data;
using Life.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Today shows three things: the date, the person's own list and one quiet line for what is done.</summary>
public sealed class IndexModel(TodayRepository today, Life.Web.Items.ItemRepository items, Life.Web.Items.PileSorter piles, Life.Web.Projects.FocusRepository focus, Life.Web.Compass.CompassRepository compass, Life.Web.Vault.VaultRepository vault, BerlinClock clock) : PageModel
{
    public string TodayLine { get; private set; } = "";

    public IReadOnlyList<TodayItem> Open { get; private set; } = [];

    public IReadOnlyList<TodayItem> Done { get; private set; } = [];

    /// <summary>As long as Life was never set up, the empty list points there. It is no extra block.</summary>
    public bool NeedsOnboarding { get; private set; }

    /// <summary>The task the stopwatch runs for, if it stands on Today.</summary>
    public Guid? RunningItemId { get; private set; }

    /// <summary>A neutral line in the evening when the vault question is still open. No content, only that it is open.</summary>
    public bool QuestionOpen { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        // The first look of the day asks for one fresh sort run. Today's own list is not touched by it.
        await piles.RequestAsync(userId, Life.Web.Items.SortMode.Day, cancellationToken).ConfigureAwait(false);
        TodayLine = clock.TodayLine;
        Open = await today.OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        NeedsOnboarding = Open.Count == 0 && (await compass.StateAsync(userId, cancellationToken).ConfigureAwait(false)).OnboardedOn is null;
        RunningItemId = (await focus.RunningAsync(userId, cancellationToken).ConfigureAwait(false))?.ItemId;
        Done = await today.DoneSinceAsync(userId, clock.DayStart, cancellationToken).ConfigureAwait(false);
        QuestionOpen = await vault.QuestionOpenAsync(userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The order of Today after dragging. A list that does not match Today exactly changes nothing.</summary>
    public async Task<IActionResult> OnPostOrderAsync([Microsoft.AspNetCore.Mvc.FromForm] List<Guid> order, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        await items.OrderTodayAsync(userId, order ?? [], cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostDoneAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        await today.MarkDoneAsync(userId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }
}
