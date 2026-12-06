using System.Globalization;
using Life.Web.Auth;
using Life.Web.Projects;
using Life.Web.Seasons;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The season: twelve weeks, at most three goals. Without one the page offers the start.</summary>
public sealed class SeasonModel(SeasonRepository seasons, BerlinClock clock) : PageModel
{
    public Season? Season { get; private set; }

    public int Week { get; private set; }

    public IReadOnlyList<DateOnly> StartChoices { get; private set; } = [];

    public IReadOnlyList<(string Code, string Name)> FreeAreas { get; private set; } = [];

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => await LoadAsync(cancellationToken).ConfigureAwait(false);

    public Task<IActionResult> OnPostStartAsync([FromForm] string? start, [FromForm] string? motto, CancellationToken cancellationToken)
        => ApplyAsync(async () =>
        {
            if (!DateOnly.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                throw new SeasonRuleException("Wähl einen Montag für den Start.");
            }

            await seasons.StartAsync(UserId, day, motto, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<IActionResult> OnPostMottoAsync([FromForm] Guid seasonId, [FromForm] string? motto, CancellationToken cancellationToken)
        => ApplyAsync(() => seasons.SaveMottoAsync(UserId, seasonId, motto, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostGoalAsync([FromForm] Guid seasonId, [FromForm] string? area, [FromForm] string? title, [FromForm] string? target, CancellationToken cancellationToken)
        => ApplyAsync(() => seasons.AddGoalAsync(UserId, seasonId, area, title, SeasonRules.Target(target), cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostDiscardAsync([FromForm] Guid seasonId, CancellationToken cancellationToken)
        => ApplyAsync(() => seasons.DiscardAsync(UserId, seasonId, cancellationToken), cancellationToken);

    private async Task<IActionResult> ApplyAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        try
        {
            await change().ConfigureAwait(false);
            return RedirectToPage("/Season");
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
        Season = await seasons.CurrentAsync(UserId, cancellationToken).ConfigureAwait(false);
        StartChoices = SeasonRules.StartChoices(clock.Today);
        if (Season is { } season)
        {
            Week = SeasonRules.Week(season.StartsOn, clock.Today);
            FreeAreas = [.. ProjectRules.Areas.Where(a => season.Goals.All(g => g.Area != a.Code))];
        }
    }
}
