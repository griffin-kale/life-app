using Life.Web.Auth;
using Life.Web.Seasons;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>One goal of the season: the number, the plan for the bad day, and its routines with this week's rating.</summary>
public sealed class GoalModel(SeasonRepository seasons, BerlinClock clock) : PageModel
{
    public SeasonGoal Goal { get; private set; } = new(Guid.Empty, "work", "", null, 0, "", "", []);

    public int Week { get; private set; }

    public string? Message { get; private set; }

    public RoutineSuggestion? Suggestion { get; private set; }

    public bool NoSuggestion { get; private set; }

    public bool CanRate => Week is >= 1 and <= SeasonRules.Weeks;

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
        => await LoadAsync(id, cancellationToken).ConfigureAwait(false) ? Page() : NotFound();

    public Task<IActionResult> OnPostSaveAsync(Guid id, [FromForm] string? title, [FromForm] string? target, [FromForm] int progress, [FromForm] string? ifText, [FromForm] string? thenText, CancellationToken cancellationToken)
        => ApplyAsync(id, () => seasons.ChangeGoalAsync(UserId, id, title, SeasonRules.Target(target), progress, ifText, thenText, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostStepAsync(Guid id, [FromForm] bool up, CancellationToken cancellationToken)
        => ApplyAsync(id, () => seasons.StepAsync(UserId, id, up, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostRoutineAsync(Guid id, [FromForm] string? title, [FromForm] string? kind, CancellationToken cancellationToken)
        => ApplyAsync(id, () => seasons.AddRoutineAsync(UserId, id, title, kind, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostSuggestAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await LoadAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return NotFound();
        }

        Suggestion = await seasons.SuggestRoutinesAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        NoSuggestion = Suggestion is null;
        return Page();
    }

    public Task<IActionResult> OnPostRateAsync(Guid id, [FromForm] Guid routineId, [FromForm] string? rating, CancellationToken cancellationToken)
        => ApplyAsync(id, async () =>
        {
            await seasons.RateAsync(UserId, routineId, rating, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    public Task<IActionResult> OnPostRemoveRoutineAsync(Guid id, [FromForm] Guid routineId, CancellationToken cancellationToken)
        => ApplyAsync(id, async () =>
        {
            await seasons.RemoveRoutineAsync(UserId, routineId, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    public async Task<IActionResult> OnPostRemoveAsync(Guid id, CancellationToken cancellationToken)
        => await seasons.RemoveGoalAsync(UserId, id, cancellationToken).ConfigureAwait(false) == 1 ? RedirectToPage("/Season") : NotFound();

    private async Task<IActionResult> ApplyAsync(Guid id, Func<Task<bool>> change, CancellationToken cancellationToken)
    {
        try
        {
            return await change().ConfigureAwait(false) ? RedirectToPage("/Goal", new { id }) : NotFound();
        }
        catch (SeasonRuleException rule)
        {
            Message = rule.Message;
            return await LoadAsync(id, cancellationToken).ConfigureAwait(false) ? Page() : NotFound();
        }
    }

    private async Task<bool> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await seasons.CurrentAsync(UserId, cancellationToken).ConfigureAwait(false) is not { } season || season.Goals.FirstOrDefault(g => g.Id == id) is not { } goal)
        {
            return false;
        }

        Goal = goal;
        Week = SeasonRules.Week(season.StartsOn, clock.Today);
        return true;
    }
}
