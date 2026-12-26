using Life.Web.Auth;
using Life.Web.Core;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Sport at noon: start and done, nothing else. The start time travels in the address, so a reload keeps the clock.</summary>
public sealed class SportModel(CoreRepository core, BerlinClock clock) : PageModel
{
    /// <summary>An older start is a forgotten one.</summary>
    private const int LongestSeconds = 2 * 3600;

    [BindProperty(SupportsGet = true, Name = "since")]
    public long? Since { get; set; }

    public bool Done { get; private set; }

    /// <summary>True when the tick came from this page and can be taken back here.</summary>
    public bool Ticked { get; private set; }

    public int? Seconds { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        (Done, Ticked) = await core.SportAsync(UserId, cancellationToken).ConfigureAwait(false);
        var passed = clock.UtcNow.ToUnixTimeSeconds() - Since;
        Seconds = passed is >= 0 and < LongestSeconds ? (int)passed : null;
    }

    public IActionResult OnPostStart() => RedirectToPage("/Sport", new { since = clock.UtcNow.ToUnixTimeSeconds() });

    public async Task<IActionResult> OnPostDoneAsync(CancellationToken cancellationToken)
    {
        await core.LogSportAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostUndoAsync(CancellationToken cancellationToken)
    {
        await core.UndoSportAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Sport", new { since = (long?)null });
    }
}
