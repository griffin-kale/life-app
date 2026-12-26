using Life.Web.Auth;
using Life.Web.Core;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// The hour on Sunday, five steps, one screen each: look back, what was neglected, three things for the week,
/// the Ponyhof list once, then what time is left for Life itself. The only place where the list is sorted.
/// </summary>
public sealed class SundayModel(SundayRepository sunday, TodayRepository today, ItemRepository items, BerlinClock clock) : PageModel
{
    public static readonly IReadOnlyList<string> Titles = ["Rückblick", "Was ist zu kurz gekommen?", "Drei Dinge für die Woche", "Ponyhof", "Restzeit für Life"];

    public SundayHour? Hour { get; private set; }

    public int MinutesLeft { get; private set; }

    public WeekLook Look { get; private set; } = new(0, 0, 0, []);

    /// <summary>The things of the week that ends.</summary>
    public IReadOnlyList<WeekThing> LastThings { get; private set; } = [];

    /// <summary>The things of the week the hour plans.</summary>
    public IReadOnlyList<WeekThing> Things { get; private set; } = [];

    public IReadOnlyList<SomedayItem> Someday { get; private set; } = [];

    public bool HasRoom => Things.Count < CoreRules.MaxThings;

    /// <summary>False for weeks before sport had its place in the day.</summary>
    public bool SportWeek => Week.AddDays(-7) >= CoreRules.SportStarts;

    public string? NeglectedName => Hour?.Neglected is { } code ? CoreRules.Wealth.First(w => w.Code == code).Name : null;

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    private DateOnly Week => CoreRules.PlannedWeek(clock.Today);

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Hour = await sunday.HourAsync(UserId, Week, cancellationToken).ConfigureAwait(false);
        if (Hour is null)
        {
            return;
        }

        MinutesLeft = CoreRules.MinutesLeft(new DateTimeOffset(DateTime.SpecifyKind(Hour.StartedAt, DateTimeKind.Utc)), clock.UtcNow);
        Things = await sunday.ThingsAsync(UserId, Week, cancellationToken).ConfigureAwait(false);
        if (Hour.Step == 1)
        {
            Look = await sunday.LookAsync(UserId, Week.AddDays(-7), cancellationToken).ConfigureAwait(false);
            LastThings = await sunday.ThingsAsync(UserId, Week.AddDays(-7), cancellationToken).ConfigureAwait(false);
        }
        else if (Hour.Step == 4)
        {
            Someday = await sunday.SomedayAsync(UserId, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IActionResult> OnPostStartAsync(CancellationToken cancellationToken)
    {
        await sunday.StartAsync(UserId, Week, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Sunday");
    }

    public async Task<IActionResult> OnPostNextAsync([FromForm] int from, CancellationToken cancellationToken)
    {
        await sunday.NextAsync(UserId, Week, from, cancellationToken).ConfigureAwait(false);
        return RedirectToPage(from == CoreRules.SundaySteps ? "/Index" : "/Sunday");
    }

    public async Task<IActionResult> OnPostBackAsync([FromForm] int from, CancellationToken cancellationToken)
    {
        await sunday.BackAsync(UserId, Week, from, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Sunday");
    }

    /// <summary>One answer is enough, so the tap also goes on.</summary>
    public async Task<IActionResult> OnPostNeglectedAsync([FromForm] string? area, [FromForm] int from, CancellationToken cancellationToken)
    {
        if (await sunday.SaveNeglectedAsync(UserId, Week, area, cancellationToken).ConfigureAwait(false))
        {
            await sunday.NextAsync(UserId, Week, from, cancellationToken).ConfigureAwait(false);
        }

        return RedirectToPage("/Sunday");
    }

    public async Task<IActionResult> OnPostAddAsync([FromForm] string? text, CancellationToken cancellationToken)
    {
        if (await today.AddToWeekAsync(UserId, text, Week, cancellationToken).ConfigureAwait(false))
        {
            return RedirectToPage("/Sunday");
        }

        Message = "Schreib etwas hinein. Drei Dinge sind das Höchste.";
        await OnGetAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostInAsync([FromForm] Guid id, CancellationToken cancellationToken)
    {
        await sunday.IntoWeekAsync(UserId, id, Week, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Sunday");
    }

    public async Task<IActionResult> OnPostOutAsync([FromForm] Guid id, CancellationToken cancellationToken)
    {
        await sunday.OutOfWeekAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Sunday");
    }

    /// <summary>Struck entries leave every list and stay in the logbook.</summary>
    public async Task<IActionResult> OnPostStrikeAsync([FromForm] Guid id, CancellationToken cancellationToken)
    {
        await items.ArchiveAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Sunday");
    }
}
