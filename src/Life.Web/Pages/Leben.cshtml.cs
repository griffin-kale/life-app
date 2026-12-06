using Life.Web.Auth;
using Life.Web.Compass;
using Life.Web.Projects;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The long view: the lifeline from twenty years down to the week, and what counts right now.</summary>
public sealed class LebenModel(CompassRepository compass, ProjectRepository projects, BerlinClock clock) : PageModel
{
    public IReadOnlyList<LifelineEntry> Lifeline { get; private set; } = [];

    public CompassState State { get; private set; } = new(null, "", null, new Dictionary<string, int>());

    public IReadOnlyList<string> ActiveProjects { get; private set; } = [];

    public string? Due { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        Lifeline = await compass.LifelineAsync(userId, cancellationToken).ConfigureAwait(false);
        State = await compass.StateAsync(userId, cancellationToken).ConfigureAwait(false);
        ActiveProjects = [.. (await projects.ListAsync(userId, cancellationToken).ConfigureAwait(false)).Where(p => p.Status == "active").Select(p => p.Name)];
        Due = CompassRules.OnboardingDue(State.OnboardedOn, clock.Today);
    }
}
