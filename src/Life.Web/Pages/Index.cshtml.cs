using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Life.Web.Core;
using Life.Web.Data;
using Life.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The start screen. With "Ruhig" on it shows only what is due: the list with at most three things, sport or the evening routine.</summary>
public sealed class IndexModel(TodayRepository today, Life.Web.Items.ItemRepository items, Life.Web.Items.PileSorter piles, Life.Web.Projects.FocusRepository focus, Life.Web.Compass.CompassRepository compass, Life.Web.Vault.VaultRepository vault, Life.Web.Calendar.CalendarRepository calendar, Life.Web.Push.PushRepository push, CoreRepository core, SundayRepository sunday, Life.Web.Together.TogetherBoard board, BerlinClock clock) : PageModel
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

    /// <summary>What is due now. Without "Ruhig" always the list.</summary>
    public DayPart Part { get; private set; }

    /// <summary>What the hour calls for, also while the three things are shown instead.</summary>
    public DayPart Hour { get; private set; }

    /// <summary>Things from before the limit of three. They stand behind and move up by themselves.</summary>
    public int Waiting { get; private set; }

    public bool HasRoom => Open.Count < CoreRules.MaxThings;

    /// <summary>The week's things that are still open and not on Today, offered while there is room.</summary>
    public IReadOnlyList<WeekThing> WeekThings { get; private set; } = [];

    /// <summary>True on a Sunday until the hour is finished.</summary>
    public bool SundayOpen { get; private set; }

    public bool SundayRunning { get; private set; }

    /// <summary>What both need in the morning: weather, clothes, appointments. Null shows the person's own side.</summary>
    public Life.Web.Together.TogetherView? Together { get; private set; }

    /// <summary>True when there is a page "Wir" to switch to.</summary>
    public bool HasTogether => board.Available;

    /// <summary>"things" shows the list although something else is due, "wir" the shared page.</summary>
    [BindProperty(SupportsGet = true, Name = "show")]
    public string? Show { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        TodayLine = clock.TodayLine;
        var quiet = Navigation.IsQuiet(HttpContext);
        if (quiet)
        {
            var times = await push.SettingsAsync(userId, cancellationToken).ConfigureAwait(false);
            var facts = await core.FactsAsync(userId, cancellationToken).ConfigureAwait(false);
            var part = CoreRules.Now(clock.Today, clock.MinuteOfDay, times.SportAt, times.EveningAt, facts.SportDone, facts.Closed);
            Hour = part;
            // Sport and the evening come first while they are due; the rest of the day starts with "Wir" (Peter, 2.1.2027).
            if (Show == "wir" || (Show is null && part == DayPart.Today))
            {
                Together = board.View();
                if (Together is not null)
                {
                    return;
                }
            }

            Part = Show == "things" && part != DayPart.Closed ? DayPart.Today : part;
            if (Part != DayPart.Today)
            {
                return;
            }

            if (clock.Today.DayOfWeek == DayOfWeek.Sunday)
            {
                var hour = await sunday.HourAsync(userId, CoreRules.PlannedWeek(clock.Today), cancellationToken).ConfigureAwait(false);
                SundayOpen = hour?.FinishedAt is null;
                SundayRunning = hour is not null;
            }
        }

        // The first look of the day asks for one fresh sort run. Today's own list is not touched by it.
        await piles.RequestAsync(userId, Life.Web.Items.SortMode.Day, cancellationToken).ConfigureAwait(false);
        var open = await today.OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        Open = [.. open.Take(CoreRules.MaxThings)];
        Waiting = open.Count - Open.Count;
        NeedsOnboarding = !quiet && Open.Count == 0 && (await compass.StateAsync(userId, cancellationToken).ConfigureAwait(false)).OnboardedOn is null;
        if (quiet && HasRoom)
        {
            WeekThings = [.. (await sunday.ThingsAsync(userId, CoreRules.Monday(clock.Today), cancellationToken).ConfigureAwait(false)).Where(t => !t.Done && !t.OnToday)];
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

    /// <summary>One of the week's things onto Today. Without a free place nothing happens.</summary>
    public async Task<IActionResult> OnPostTakeAsync(Guid id, CancellationToken cancellationToken)
    {
        await items.PutOnTodayAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, id, clock.Today, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index", new { show = Show });
    }

    /// <summary>The order of Today after dragging. A list that does not match Today exactly changes nothing.</summary>
    public async Task<IActionResult> OnPostOrderAsync([Microsoft.AspNetCore.Mvc.FromForm] List<Guid> order, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        await items.OrderTodayAsync(userId, order ?? [], cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index", new { show = Show });
    }

    public async Task<IActionResult> OnPostDoneAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        await today.MarkDoneAsync(userId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index", new { show = Show });
    }
}
