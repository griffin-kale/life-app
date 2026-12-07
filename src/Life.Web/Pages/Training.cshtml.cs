using System.Globalization;
using Life.Web.Auth;
using Life.Web.Body;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Today's strength session as one form: reps per set, pump and soreness per muscle, joints once.</summary>
public sealed class TrainingModel(BodyRepository body, BerlinClock clock) : PageModel
{
    public TrainingPlan Plan { get; private set; } = TrainingRules.Start(DateOnly.MinValue);

    public Session Session { get; private set; } = new(1, "", []);

    public IReadOnlyList<string>? Hints { get; private set; }

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => await LoadAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostAsync([FromForm] int minutes, [FromForm] string? joints, [FromForm] string? note, CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        var results = Session.Exercises.Select(e => new Result(e.Code, [.. Request.Form["reps_" + e.Code].Select(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)])).ToList();
        var feedback = Session.Exercises.Where(e => results.Any(r => r.Exercise == e.Code && r.Reps.Any(n => n > 0))).ToDictionary(
            e => e.Muscle,
            e => new MuscleFeedback(Request.Form["pump_" + e.Muscle].FirstOrDefault(), Request.Form["soreness_" + e.Muscle].FirstOrDefault(), joints));
        var hints = await body.FinishStrengthAsync(UserId, results, feedback, minutes, note, cancellationToken).ConfigureAwait(false);
        if (hints is null)
        {
            Message = "Trag mindestens einen Satz ein.";
            return Page();
        }

        Hints = hints;
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostSessionsAsync([FromForm] int sessions, CancellationToken cancellationToken)
    {
        await body.SetSessionsAsync(UserId, sessions, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Training");
    }

    public async Task<IActionResult> OnPostSwapAsync([FromForm] string? muscle, CancellationToken cancellationToken)
    {
        await body.SwapAsync(UserId, muscle, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Training");
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Plan = await body.PlanAsync(UserId, cancellationToken).ConfigureAwait(false);
        Session = TrainingRules.Plan(Plan, clock.Today);
    }
}
