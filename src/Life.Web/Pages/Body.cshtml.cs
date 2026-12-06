using Life.Web.Auth;
using Life.Web.Body;
using Life.Web.Security;
using Life.Web.Whoop;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Body: this week's training, today's protein, quick entries for cardio and weight.</summary>
public sealed class BodyModel(BodyRepository body, WhoopRepository whoop, Life.Web.Rest.RestRepository rest, BerlinClock clock) : PageModel
{
    public BodyWeek Week { get; private set; } = new(0, 3, 0, 0, 0, false);

    public FoodDay Food { get; private set; } = new([], 0, 0, 0, 0, FoodRules.ProteinGoal(null), null);

    public string? Message { get; private set; }

    public Life.Web.Rest.RestWeek Rest { get; private set; } = new(0, 0);

    public WhoopStatus Whoop { get; private set; } = new(false, false, null, null, [], null);

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => await LoadAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostCardioAsync([FromForm] string? kind, [FromForm] int minutes, CancellationToken cancellationToken)
    {
        await body.LogCardioAsync(UserId, kind, minutes, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Body");
    }

    public async Task<IActionResult> OnPostWeightAsync([FromForm] string? weight, CancellationToken cancellationToken)
    {
        if (FoodRules.Weight(weight) is not { } kg && !string.IsNullOrWhiteSpace(weight))
        {
            Message = "Gewicht in Kilo, zwischen 30 und 250.";
            await LoadAsync(cancellationToken).ConfigureAwait(false);
            return Page();
        }

        await body.SetWeightAsync(UserId, FoodRules.Weight(weight), cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Body");
    }

    public async Task<IActionResult> OnPostWhoopSyncAsync(CancellationToken cancellationToken)
    {
        await whoop.SyncAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Body");
    }

    public async Task<IActionResult> OnPostWhoopUnlinkAsync(CancellationToken cancellationToken)
    {
        await whoop.UnlinkAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Body");
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Week = await body.WeekAsync(UserId, cancellationToken).ConfigureAwait(false);
        Food = await body.FoodDayAsync(UserId, cancellationToken).ConfigureAwait(false);
        Rest = await rest.WeekAsync(UserId, cancellationToken).ConfigureAwait(false);
        Whoop = await whoop.StatusAsync(UserId, clock.Today, cancellationToken).ConfigureAwait(false);
    }
}
