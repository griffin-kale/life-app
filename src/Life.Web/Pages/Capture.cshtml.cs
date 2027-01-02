using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Life.Web.Core;
using Life.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Capture: onto Today while a place is free, onto the Ponyhof list always.</summary>
public sealed class CaptureModel(TodayRepository today, Life.Web.Items.ItemRepository items, SundayRepository sunday, Life.Web.Security.BerlinClock clock) : PageModel
{
    public bool Rejected { get; private set; }

    public bool HasRoom { get; private set; }

    /// <summary>Today was full, so the text is still here and waits for the other button.</summary>
    public bool Full { get; private set; }

    public string Text { get; private set; } = "";

    /// <summary>What stands on Today, for "Was weicht?".</summary>
    public IReadOnlyList<TodayItem> Open { get; private set; } = [];

    public IReadOnlyList<WeekThing> WeekThings { get; private set; } = [];

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        HasRoom = await RoomAsync(cancellationToken).ConfigureAwait(false);
        WeekThings = [.. (await sunday.ThingsAsync(UserId, CoreRules.Monday(clock.Today), cancellationToken).ConfigureAwait(false)).Where(t => !t.Done && !t.OnToday)];
    }

    /// <summary>One gives way to the Ponyhof list and the new thing takes its place. The empty id means the new one gives way.</summary>
    public async Task<IActionResult> OnPostSwapAsync([FromForm] string? text, [FromForm] Guid id, CancellationToken cancellationToken)
    {
        if (id != Guid.Empty && !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= TodayRepository.MaxTextLength)
        {
            await items.MoveToPileAsync(UserId, id, "parked", clock.Today, cancellationToken).ConfigureAwait(false);
            if (await today.AddAsync(UserId, text, cancellationToken).ConfigureAwait(false))
            {
                return RedirectToPage("/Index", new { show = "things" });
            }
        }

        await today.AddSomedayAsync(UserId, text, cancellationToken).ConfigureAwait(false);
        return id == Guid.Empty ? RedirectToPage("/Index", new { show = "things" }) : RedirectToPage("/Ponyhof");
    }

    public async Task<IActionResult> OnPostAsync([FromForm] string? text, [FromForm] string? to, CancellationToken cancellationToken)
    {
        HasRoom = await RoomAsync(cancellationToken).ConfigureAwait(false);
        // Sent with the keyboard and no button: onto Today if there is room, else onto the list.
        var someday = to == "someday" || (to != "today" && !HasRoom);
        if (someday ? await today.AddSomedayAsync(UserId, text, cancellationToken).ConfigureAwait(false) : await today.AddAsync(UserId, text, cancellationToken).ConfigureAwait(false))
        {
            return someday ? RedirectToPage("/Ponyhof") : RedirectToPage("/Index", new { show = "things" });
        }

        Rejected = true;
        HasRoom = await RoomAsync(cancellationToken).ConfigureAwait(false);
        Text = text ?? "";
        Full = !someday && !HasRoom && !string.IsNullOrWhiteSpace(text);
        if (Full)
        {
            Open = [.. (await today.OpenAsync(UserId, cancellationToken).ConfigureAwait(false)).Take(CoreRules.MaxThings)];
        }

        return Page();
    }

    private async Task<bool> RoomAsync(CancellationToken cancellationToken)
        => (await today.OpenAsync(UserId, cancellationToken).ConfigureAwait(false)).Count < CoreRules.MaxThings;
}
