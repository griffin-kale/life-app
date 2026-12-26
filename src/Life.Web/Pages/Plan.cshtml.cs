using Life.Web.Auth;
using Life.Web.Items;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

public sealed record PlanSection(string Code, string Name, IReadOnlyList<PileItem> Items);

/// <summary>Everything that is not for today: Claude's suggestions first, then the piles.</summary>
public sealed class PlanModel(PileSorter piles, ItemRepository items, Life.Web.Projects.FocusRepository focus, Life.Web.Checkins.CheckinRepository checkins, BerlinClock clock) : PageModel
{
    private static readonly (string Code, string Name)[] Order =
        [("now", "Vorschläge für heute"), ("week", "Diese Woche"), ("delegate", "Delegieren"), ("parked", "Geparkt"), ("drop", "Vielleicht streichen")];

    public IReadOnlyList<PlanSection> Sections { get; private set; } = [];

    public string? Error { get; private set; }

    public bool Running { get; private set; }

    public bool FocusRunning { get; private set; }

    /// <summary>The check-in that fits the hour and is still open: "morning", "evening" or none.</summary>
    public string? DueCheckin { get; private set; }

    public bool WeekOpen { get; private set; }

    /// <summary>Set after "Auf Heute" found no free place.</summary>
    [BindProperty(SupportsGet = true, Name = "full")]
    public bool Full { get; set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var (rows, error, running) = await piles.PlanAsync(UserId, cancellationToken).ConfigureAwait(false);
        FocusRunning = await focus.RunningAsync(UserId, cancellationToken).ConfigureAwait(false) is not null;
        var state = await checkins.StateAsync(UserId, cancellationToken).ConfigureAwait(false);
        DueCheckin = Life.Web.Checkins.CheckinRules.DueNow(clock.MinuteOfDay, state.MorningDone, state.EveningDone);
        WeekOpen = !state.WeekStarted;
        Error = error;
        Running = running;
        Sections = [.. Order.Select(o => new PlanSection(o.Code, o.Name, [.. rows.Where(r => r.Pile == o.Code)])).Where(s => s.Items.Count > 0)];
    }

    public async Task<IActionResult> OnPostTodayAsync(Guid id, CancellationToken cancellationToken)
    {
        var taken = await items.PutOnTodayAsync(UserId, id, clock.Today, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Plan", taken ? null : new { full = true });
    }

    public async Task<IActionResult> OnPostSortAsync(CancellationToken cancellationToken)
    {
        await piles.AskAgainAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Plan");
    }
}
