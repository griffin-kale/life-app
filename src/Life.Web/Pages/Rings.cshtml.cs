using Life.Web.Auth;
using Life.Web.Bearings;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The compass: this week's ring per area of life, its parts, the last eight weeks and the level.</summary>
public sealed class RingsModel(RingRepository rings, MilestoneRepository milestones) : PageModel
{
    public IReadOnlyList<WeekRings> Weeks { get; private set; } = [];

    public WeekRings Now => Weeks[^1];

    public IReadOnlyDictionary<string, Level> Levels { get; private set; } = new Dictionary<string, Level>();

    public Level Total { get; private set; } = RingRules.LevelFor(0);

    public IReadOnlyList<MilestoneState> Milestones { get; private set; } = [];

    /// <summary>Names of milestones reached since the last look.</summary>
    public IReadOnlyList<string> NewMilestones { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        Weeks = await rings.WeeksAsync(userId, cancellationToken).ConfigureAwait(false);
        (Milestones, NewMilestones) = await milestones.UpdateAsync(userId, Weeks, cancellationToken).ConfigureAwait(false);
        Levels = RingRules.Levels(Weeks);
        Total = RingRules.Total(Weeks);
    }
}
