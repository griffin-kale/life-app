using System.Globalization;
using Life.Web.Auth;
using Life.Web.Seasons;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The challenge: today's standards to tick, the days as a grid, jokers. Without one the page offers the start.</summary>
public sealed class ChallengeModel(ChallengeRepository challenges, BerlinClock clock) : PageModel
{
    public Challenge? Current { get; private set; }

    public DateOnly Today { get; private set; }

    public int DayNumber { get; private set; }

    public DateOnly End { get; private set; }

    public DayRating Rating { get; private set; } = new(0, false, false);

    public IReadOnlyList<GridCell> Grid { get; private set; } = [];

    public IReadOnlyList<LifeTask> Life { get; private set; } = [];

    public IReadOnlyList<string> Missing { get; private set; } = [];

    public ChallengeOverview? Overview { get; private set; }

    /// <summary>The days a joker can be set on right now, with their label.</summary>
    public IReadOnlyList<(DateOnly Day, string Label)> JokerChoices { get; private set; } = [];

    public string? Message { get; private set; }

    public bool IsJokerToday => Current is { } challenge && challenge.JokerDays.Contains(Today);

    public bool Over => Current is not null && Today > End;

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        // The first look of a challenge day prescribes its five life tasks. After that the call does nothing.
        await challenges.PrescribeAsync(UserId, cancellationToken).ConfigureAwait(false);
        await LoadAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<IActionResult> OnPostLifeAsync([FromForm] string? area, [FromForm] bool done, CancellationToken cancellationToken)
        => ApplyAsync(() => challenges.TickLifeAsync(UserId, area, done, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostStartAsync([FromForm] string? name, [FromForm] int days, [FromForm] bool tomorrow, [FromForm] string? standard1, [FromForm] string? standard2, [FromForm] string? standard3,
        [FromForm] bool focus1, [FromForm] bool focus2, [FromForm] bool focus3, CancellationToken cancellationToken)
        => ApplyAsync(() => challenges.StartAsync(UserId, name, days, clock.Today.AddDays(tomorrow ? 1 : 0), [standard1, standard2, standard3], [focus1, focus2, focus3], cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostMarkAsync([FromForm] Guid standardId, [FromForm] int value, CancellationToken cancellationToken)
        => ApplyAsync(() => challenges.MarkAsync(UserId, standardId, value, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostJokerAsync([FromForm] string? day, [FromForm] bool set, CancellationToken cancellationToken)
        => ApplyAsync(async () =>
        {
            if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                throw new SeasonRuleException("Diesen Tag gibt es nicht.");
            }

            await challenges.JokerAsync(UserId, parsed, set, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<IActionResult> OnPostEndAsync(CancellationToken cancellationToken)
        => ApplyAsync(() => challenges.EndAsync(UserId, cancellationToken), cancellationToken);

    private async Task<IActionResult> ApplyAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        try
        {
            await change().ConfigureAwait(false);
            return RedirectToPage("/Challenge");
        }
        catch (SeasonRuleException rule)
        {
            Message = rule.Message;
            await LoadAsync(cancellationToken).ConfigureAwait(false);
            return Page();
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Today = clock.Today;
        Current = await challenges.OpenAsync(UserId, cancellationToken).ConfigureAwait(false);
        if (Current is not { } challenge)
        {
            return;
        }

        DayNumber = ChallengeRules.DayNumber(challenge.StartsOn, Today, challenge.JokerDays, challenge.Days);
        End = ChallengeRules.End(challenge.StartsOn, challenge.JokerDays, challenge.Days);
        Rating = ChallengeRules.RateDay(challenge, Today);
        Missing = ChallengeRules.Missing(challenge, Today);
        Life = challenge.Life.TryGetValue(Today, out var tasks) ? tasks : [];
        Overview = ChallengeRules.Overview(challenge, Today);
        Grid = ChallengeRules.Grid(challenge, Today);
        (DateOnly Day, string Label)[] candidates = [(Today, "Heute"), (Today.AddDays(1), "Morgen")];
        JokerChoices = [.. candidates.Where(c => ChallengeRules.JokerError(challenge, c.Day, Today, clock.MinuteOfDay, true) is null)];
    }
}
