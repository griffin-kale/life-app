using Life.Web.Auth;
using Life.Web.Compass;
using Life.Web.Projects;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The long view: the lifeline from twenty years down to the week, and what counts right now.</summary>
public sealed class LebenModel(CompassRepository compass, ProjectRepository projects, Life.Web.Seasons.SeasonRepository seasons, Life.Web.Seasons.ChallengeRepository challenges, Life.Web.Checkins.CheckinRepository checkins, BerlinClock clock) : PageModel
{
    public IReadOnlyList<LifelineEntry> Lifeline { get; private set; } = [];

    public CompassState State { get; private set; } = new(null, "", null, new Dictionary<string, int>());

    public IReadOnlyList<string> ActiveProjects { get; private set; } = [];

    public string? Due { get; private set; }

    public bool WeekStarted { get; private set; }

    public string SeasonLine { get; private set; } = "Noch keine";

    public string ChallengeLine { get; private set; } = "Noch keine";

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        Lifeline = await compass.LifelineAsync(userId, cancellationToken).ConfigureAwait(false);
        State = await compass.StateAsync(userId, cancellationToken).ConfigureAwait(false);
        ActiveProjects = [.. (await projects.ListAsync(userId, cancellationToken).ConfigureAwait(false)).Where(p => p.Status == "active").Select(p => p.Name)];
        Due = CompassRules.OnboardingDue(State.OnboardedOn, clock.Today);
        WeekStarted = (await checkins.StateAsync(userId, cancellationToken).ConfigureAwait(false)).WeekStarted;
        if (await seasons.CurrentAsync(userId, cancellationToken).ConfigureAwait(false) is { } season)
        {
            var week = Life.Web.Seasons.SeasonRules.Week(season.StartsOn, clock.Today);
            var goals = season.Goals.Count == 0 ? "noch kein Ziel" : string.Join(", ", season.Goals.Select(g => g.Title));
            SeasonLine = (week == 0 ? "Startet bald" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Woche {week} von {Life.Web.Seasons.SeasonRules.Weeks}")) + " · " + goals;
        }

        if (await challenges.OpenAsync(userId, cancellationToken).ConfigureAwait(false) is { } challenge)
        {
            var day = Life.Web.Seasons.ChallengeRules.DayNumber(challenge.StartsOn, clock.Today, challenge.JokerDays, challenge.Days);
            ChallengeLine = challenge.Name + (day > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $" · Tag {day} von {challenge.Days}") : "");
        }
    }
}
