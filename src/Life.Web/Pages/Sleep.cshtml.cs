using Life.Web.Auth;
using Life.Web.Body;
using Life.Web.Security;
using Life.Web.Whoop;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The last seven nights. They come from WHOOP; without the link last night can be entered by hand.</summary>
public sealed class SleepModel(WhoopRepository whoop, DayRepository days, BerlinClock clock) : PageModel
{
    public WhoopStatus Whoop { get; private set; } = new(false, false, null, null, [], null);

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
        => Whoop = await whoop.StatusAsync(UserId, clock.Today, cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostAsync([FromForm] int hours, [FromForm] int minutes, CancellationToken cancellationToken)
    {
        if (hours is >= 0 and <= 16 && minutes is >= 0 and <= 59 && await days.SaveNightAsync(UserId, (hours * 60) + minutes, cancellationToken).ConfigureAwait(false))
        {
            return Redirect("/");
        }

        Message = "Trag zwischen 1 und 16 Stunden ein.";
        await OnGetAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }
}
