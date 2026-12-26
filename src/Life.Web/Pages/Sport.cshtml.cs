using Life.Web.Auth;
using Life.Web.Core;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// Sport at noon: start and done. In the quiet view also the kind and a switch to ten minutes of rest.
/// Start time, mode and kind travel in the address, so a reload keeps them.
/// </summary>
public sealed class SportModel(CoreRepository core, BerlinClock clock) : PageModel
{
    /// <summary>An older start is a forgotten one.</summary>
    private const int LongestSeconds = 2 * 3600;

    [BindProperty(SupportsGet = true, Name = "since")]
    public long? Since { get; set; }

    [BindProperty(SupportsGet = true, Name = "mode")]
    public string? Mode { get; set; }

    [BindProperty(SupportsGet = true, Name = "art")]
    public string? Art { get; set; }

    [BindProperty(SupportsGet = true, Name = "rested")]
    public bool Rested { get; set; }

    public bool Pause => Mode == "ruhe";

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
        if (!Pause)
        {
            Art = CoreRules.SportKind(Art);
            return;
        }

        string[] kinds = [.. CoreRules.PauseKinds.Select(k => k.Code)];
        if (!kinds.Contains(Art))
        {
            Art = await core.LastRestAsync(UserId, kinds, cancellationToken).ConfigureAwait(false) ?? kinds[0];
        }
    }

    public IActionResult OnPostStart() => RedirectToPage("/Sport", new { since = clock.UtcNow.ToUnixTimeSeconds(), art = CoreRules.SportKind(Art) });

    public async Task<IActionResult> OnPostDoneAsync(CancellationToken cancellationToken)
    {
        await core.LogSportAsync(UserId, CoreRules.SportKind(Art), cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostUndoAsync(CancellationToken cancellationToken)
    {
        await core.UndoSportAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Sport", new { since = (long?)null, art = CoreRules.SportKind(Art) });
    }
}
