using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Life.Web.Data;
using Life.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Today shows three things: the date, the person's own list and one quiet line for what is done.</summary>
public sealed class IndexModel(TodayRepository today, Life.Web.Items.ItemRepository items, Life.Web.Items.PileSorter piles, Life.Web.Projects.FocusRepository focus, Life.Web.Compass.CompassRepository compass, Life.Web.Vault.VaultRepository vault, Life.Web.Calendar.CalendarRepository calendar, Life.Web.Body.DayRepository days, BerlinClock clock) : PageModel
{
    public string TodayLine { get; private set; } = "";


    public IReadOnlyList<TodayItem> Open { get; private set; } = [];

    public IReadOnlyList<TodayItem> Done { get; private set; } = [];

    /// <summary>As long as Life was never set up, the empty list points there. It is no extra block.</summary>
    public bool NeedsOnboarding { get; private set; }

    /// <summary>The task the stopwatch runs for, if it stands on Today.</summary>
    public Guid? RunningItemId { get; private set; }

    /// <summary>A neutral line in the evening when the vault question is still open. No content, only that it is open.</summary>
    public bool QuestionOpen { get; private set; }

    /// <summary>The rest of today's appointments for the column "Als Nächstes" on wide screens (Peter, 8.12.2026). Empty hides the column.</summary>
    public IReadOnlyList<(string Time, string Title)> Next { get; private set; } = [];

    /// <summary>Movement, rest, family and sleep, only while "Ruhig" is on.</summary>
    public Life.Web.Body.DailyView? Daily { get; private set; }

    /// <summary>The goal of this week, only while "Ruhig" is on. Null when none was set since Monday.</summary>
    public string? WeekGoal { get; private set; }

    /// <summary>The goal in twenty years, shown small under the week's goal.</summary>
    public string? TwentyGoal { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        // The first look of the day asks for one fresh sort run. Today's own list is not touched by it.
        await piles.RequestAsync(userId, Life.Web.Items.SortMode.Day, cancellationToken).ConfigureAwait(false);
        TodayLine = clock.TodayLine;
        Open = await today.OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        NeedsOnboarding = Open.Count == 0 && (await compass.StateAsync(userId, cancellationToken).ConfigureAwait(false)).OnboardedOn is null;
        if (Navigation.IsQuiet(HttpContext))
        {
            (WeekGoal, TwentyGoal) = await compass.TodayGoalsAsync(userId, clock.WeekStart, cancellationToken).ConfigureAwait(false);
            Daily = await days.TodayAsync(userId, cancellationToken).ConfigureAwait(false);
        }

        RunningItemId = (await focus.RunningAsync(userId, cancellationToken).ConfigureAwait(false))?.ItemId;
        Done = await today.DoneSinceAsync(userId, clock.DayStart, cancellationToken).ConfigureAwait(false);
        QuestionOpen = await vault.QuestionOpenAsync(userId, cancellationToken).ConfigureAwait(false);
        if (await calendar.AvailableAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            var now = clock.UtcNow;
            Next = [.. (await calendar.AppointmentsAsync(userId, clock.Today, 1, cancellationToken).ConfigureAwait(false))
                .Where(a => !a.AllDay && a.End > now).Take(6).Select(a => (BerlinClock.TimeOfDay(a.Start), a.Title))];
        }
    }

    /// <summary>The order of Today after dragging. A list that does not match Today exactly changes nothing.</summary>
    public async Task<IActionResult> OnPostMoveAsync([Microsoft.AspNetCore.Mvc.FromServices] Life.Web.Body.BodyRepository body, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        var plan = (await days.TodayAsync(userId, cancellationToken).ConfigureAwait(false)).Move;
        if (plan != Life.Web.Body.DailyRules.Strength)
        {
            await body.LogCardioAsync(userId, plan.Code, plan.Minutes, cancellationToken).ConfigureAwait(false);
        }

        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostRestAsync([Microsoft.AspNetCore.Mvc.FromServices] Life.Web.Rest.RestRepository rest, CancellationToken cancellationToken)
    {
        await rest.LogAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, "silence", Life.Web.Body.DailyRules.RestMinutes * 60, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostUndoMoveAsync(CancellationToken cancellationToken)
    {
        await days.UndoMoveAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostUndoRestAsync(CancellationToken cancellationToken)
    {
        await days.UndoRestAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostFamilyAsync(CancellationToken cancellationToken)
    {
        await days.LogFamilyAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostUndoFamilyAsync(CancellationToken cancellationToken)
    {
        await days.UndoFamilyAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostOrderAsync([Microsoft.AspNetCore.Mvc.FromForm] List<Guid> order, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        await items.OrderTodayAsync(userId, order ?? [], cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostDoneAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        await today.MarkDoneAsync(userId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }
}
