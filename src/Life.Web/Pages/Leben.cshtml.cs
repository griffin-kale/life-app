using Life.Web.Auth;
using Life.Web.Compass;
using Life.Web.Projects;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The long view: the lifeline from twenty years down to the week, and what counts right now.</summary>
public sealed class LebenModel(CompassRepository compass, ProjectRepository projects, Life.Web.Seasons.SeasonRepository seasons, Life.Web.Seasons.ChallengeRepository challenges, Life.Web.Checkins.CheckinRepository checkins, Life.Web.Bearings.RingRepository rings, Life.Web.Calendar.CalendarRepository calendar, BerlinClock clock) : PageModel
{
    public IReadOnlyList<LifelineEntry> Lifeline { get; private set; } = [];

    public CompassState State { get; private set; } = new(null, "", null, new Dictionary<string, int>());

    public IReadOnlyList<string> ActiveProjects { get; private set; } = [];

    public string? Due { get; private set; }

    public bool WeekStarted { get; private set; }

    public string SeasonLine { get; private set; } = "Noch keine";

    public string ChallengeLine { get; private set; } = "Noch keine";

    /// <summary>This week's ring per area of life, 0 to 1, null where no part has data yet.</summary>
    public IReadOnlyDictionary<string, double?> Rings { get; private set; } = new Dictionary<string, double?>();

    /// <summary>The mean of all rings per week, oldest first. A ring without data counts as nothing.</summary>
    public IReadOnlyList<double> Trend { get; private set; } = [];

    public bool CalendarConnected { get; private set; }

    /// <summary>The next appointment today as "14:00 Titel", or null.</summary>
    public string? NextAppointment { get; private set; }

    public double? Ring(string code) => Rings.TryGetValue(code, out var value) ? value : null;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        if (Navigation.IsQuiet(HttpContext))
        {
            // "Mehr" is a plain list of links.
            return;
        }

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

        var weeks = await rings.WeeksAsync(userId, cancellationToken).ConfigureAwait(false);
        if (weeks.Count > 0)
        {
            Rings = weeks[^1].Rings;
            Trend = [.. weeks.Select(w => w.Rings.Values.Average(r => r ?? 0))];
        }

        CalendarConnected = await calendar.AvailableAsync(userId, cancellationToken).ConfigureAwait(false);
        if (CalendarConnected)
        {
            var now = clock.UtcNow;
            var next = (await calendar.AppointmentsAsync(userId, clock.Today, 1, cancellationToken).ConfigureAwait(false)).FirstOrDefault(a => !a.AllDay && a.End > now);
            if (next is not null)
            {
                NextAppointment = BerlinClock.TimeOfDay(next.Start) + " " + next.Title;
            }
        }

        if (await challenges.OpenAsync(userId, cancellationToken).ConfigureAwait(false) is { } challenge)
        {
            var day = Life.Web.Seasons.ChallengeRules.DayNumber(challenge.StartsOn, clock.Today, challenge.JokerDays, challenge.Days);
            ChallengeLine = challenge.Name + (day > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $" · Tag {day} von {challenge.Days}") : "");
        }
    }
}
