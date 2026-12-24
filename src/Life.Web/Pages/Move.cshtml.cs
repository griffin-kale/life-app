using Life.Web.Auth;
using Life.Web.Body;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Movement besides strength, from the lens on Heute: what and how long, one button.</summary>
public sealed class MoveModel(BodyRepository body, DayRepository days) : PageModel
{
    public static readonly IReadOnlyList<(string Code, string Name)> Kinds = [("walk", "Gehen"), ("intervals", "Intervalle"), ("zone2", "Zone 2"), ("mobility", "Beweglichkeit")];

    public string Chosen { get; private set; } = "walk";

    public int Minutes { get; private set; } = DailyRules.Walk.Minutes;

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var plan = (await days.TodayAsync(UserId, cancellationToken).ConfigureAwait(false)).Move;
        if (plan == DailyRules.Intervals)
        {
            (Chosen, Minutes) = (plan.Code, plan.Minutes);
        }
    }

    public async Task<IActionResult> OnPostAsync([FromForm] string? kind, [FromForm] int minutes, CancellationToken cancellationToken)
        => await body.LogCardioAsync(UserId, kind, minutes, cancellationToken).ConfigureAwait(false) ? Redirect("/") : Redirect("/move");
}
