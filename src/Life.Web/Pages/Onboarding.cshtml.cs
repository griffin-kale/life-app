using Life.Web.Auth;
using Life.Web.Compass;
using Life.Web.Projects;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

public sealed record OnboardingStep(string Name, string Url, bool Done);

/// <summary>Sets everything up once: lifeline, where the person stands, the bottleneck and up to three projects. After that once a year.</summary>
public sealed class OnboardingModel(CompassRepository compass, ProjectRepository projects) : PageModel
{
    public IReadOnlyList<OnboardingStep> Steps { get; private set; } = [];

    public int Open => Steps.Count(s => !s.Done);

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var line = await compass.LifelineAsync(UserId, cancellationToken).ConfigureAwait(false);
        var state = await compass.StateAsync(UserId, cancellationToken).ConfigureAwait(false);
        var hasProject = (await projects.ListAsync(UserId, cancellationToken).ConfigureAwait(false)).Any(p => p.Status == "active");
        Steps =
        [
            .. line.Select(e => new OnboardingStep("Lebenslinie: " + e.Level.Name, $"/lifeline/{e.Level.Code}?from=onboarding", e.Goal.Length > 0)),
            new OnboardingStep("Standort und Engpass", "/compass?from=onboarding", state.BottleneckArea is not null && state.Ratings.Count == CompassRules.LifeAreas.Count),
            new OnboardingStep("Bis zu drei Projekte", "/projects", hasProject),
        ];
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        await compass.FinishOnboardingAsync(UserId, cancellationToken).ConfigureAwait(false);
        return Redirect("/leben");
    }
}
