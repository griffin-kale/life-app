using Microsoft.AspNetCore.Http.Features;
using Life.Web.Auth;
using Life.Web.Core;
using Life.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Capture: onto Today while a place is free, onto the Ponyhof list always.</summary>
public sealed class CaptureModel(TodayRepository today) : PageModel
{
    public bool Rejected { get; private set; }

    public bool HasRoom { get; private set; }

    /// <summary>Today was full, so the text is still here and waits for the other button.</summary>
    public bool Full { get; private set; }

    public string Text { get; private set; } = "";

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => HasRoom = await RoomAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostAsync([FromForm] string? text, [FromForm] string? to, CancellationToken cancellationToken)
    {
        HasRoom = await RoomAsync(cancellationToken).ConfigureAwait(false);
        // Sent with the keyboard and no button: onto Today if there is room, else onto the list.
        var someday = to == "someday" || (to != "today" && !HasRoom);
        if (someday ? await today.AddSomedayAsync(UserId, text, cancellationToken).ConfigureAwait(false) : await today.AddAsync(UserId, text, cancellationToken).ConfigureAwait(false))
        {
            return RedirectToPage(someday ? "/Ponyhof" : "/Index");
        }

        Rejected = true;
        HasRoom = await RoomAsync(cancellationToken).ConfigureAwait(false);
        Text = text ?? "";
        Full = !someday && !HasRoom && !string.IsNullOrWhiteSpace(text);
        return Page();
    }

    private async Task<bool> RoomAsync(CancellationToken cancellationToken)
        => (await today.OpenAsync(UserId, cancellationToken).ConfigureAwait(false)).Count < CoreRules.MaxThings;
}
