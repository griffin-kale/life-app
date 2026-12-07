using Life.Web.Auth;
using Life.Web.Week;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The week: seven days as tabs with appointments and free time, then the rhythms. Works without script.</summary>
public sealed class DaysModel(WeekRepository week) : PageModel
{
    public WeekView Week { get; private set; } = null!;

    [BindProperty(SupportsGet = true, Name = "day")]
    public DateOnly? Day { get; set; }

    public WeekDay? Selected { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Week = await week.WeekAsync(UserId, cancellationToken).ConfigureAwait(false);
        Selected = Week.Days.FirstOrDefault(d => d.Day == Day) ?? Week.Days.FirstOrDefault(d => d.Day == Week.Today);
    }
}
