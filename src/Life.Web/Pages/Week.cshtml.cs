using Life.Web.Auth;
using Life.Web.Checkins;
using Life.Web.Compass;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The start of the week: last week in numbers, a few statements to tap, the bottleneck, and the goal for this week.</summary>
public sealed class WeekModel(CheckinRepository checkins, CompassRepository compass) : PageModel
{
    public WeekReview Review { get; private set; } = new(0, 0, []);

    public CheckinState State { get; private set; } = new(false, false, false, false, true, null);

    public CompassState Compass { get; private set; } = new(null, "", null, new Dictionary<string, int>());

    public string WeekGoal { get; private set; } = "";

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Answers { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => await LoadAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostAsync([FromForm] string? goal, CancellationToken cancellationToken)
    {
        var form = Request.Form.ToDictionary(f => f.Key, f => (IReadOnlyList<string>)[.. f.Value.Select(v => v ?? "")]);
        if (!await checkins.SaveAsync(UserId, "week", form, cancellationToken).ConfigureAwait(false))
        {
            Message = "Tipp bitte jede Aussage an.";
            await LoadAsync(cancellationToken).ConfigureAwait(false);
            Answers = form;
            WeekGoal = goal ?? "";
            return Page();
        }

        var line = await compass.LifelineAsync(UserId, cancellationToken).ConfigureAwait(false);
        await compass.SaveLevelAsync(UserId, "week", goal, line.First(e => e.Level.Code == "week").Work, cancellationToken).ConfigureAwait(false);
        await checkins.StartWeekAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Leben");
    }

    public string Chosen(string code) => Answers.TryGetValue(code, out var value) && value.Count > 0 ? value[0] : "";

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Review = await checkins.ReviewAsync(UserId, cancellationToken).ConfigureAwait(false);
        State = await checkins.StateAsync(UserId, cancellationToken).ConfigureAwait(false);
        Compass = await compass.StateAsync(UserId, cancellationToken).ConfigureAwait(false);
        WeekGoal = (await compass.LifelineAsync(UserId, cancellationToken).ConfigureAwait(false)).First(e => e.Level.Code == "week").Goal;
    }
}
