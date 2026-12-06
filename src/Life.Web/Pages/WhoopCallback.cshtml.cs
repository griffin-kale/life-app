using Life.Web.Security;
using Life.Web.Whoop;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// The return from WHOOP. It comes from another site, so the session cookie is missing on purpose.
/// The one-time state says whose return it is. Code and state never go into the log.
/// </summary>
public sealed class WhoopCallbackModel(WhoopRepository whoop, RateLimiter limiter) : PageModel
{
    public bool Linked { get; private set; }

    public async Task<IActionResult> OnGetAsync([FromQuery] string? code, [FromQuery] string? state, CancellationToken cancellationToken)
    {
        if (!await limiter.AllowAsync("whoop-callback", 20, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests);
        }

        if (await whoop.FinishAsync(state, code, cancellationToken).ConfigureAwait(false) is { } userId)
        {
            Linked = true;
            await whoop.SyncAsync(userId, cancellationToken).ConfigureAwait(false);
        }

        return Page();
    }
}
