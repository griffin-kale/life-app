using Life.Web.Auth;
using Life.Web.Core;
using Life.Web.Rest;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The evening routine: one question, ten minutes of rest, then the day is closed. The answer never goes to Claude.</summary>
public sealed class RoutineModel(CoreRepository core, RestRepository rest, Life.Web.Data.TodayRepository today, Life.Web.Security.BerlinClock clock) : PageModel
{
    /// <summary>The kinds of rest that exist with ten minutes.</summary>
    public static readonly IReadOnlyList<RestTemplate> Kinds = [.. RestRules.Templates.Where(t => t.Minutes.Contains(CoreRules.RestMinutes))];

    public string Made { get; private set; } = "";

    /// <summary>What got done today, oldest first. No counter.</summary>
    public IReadOnlyList<Life.Web.Data.TodayItem> Done { get; private set; } = [];

    /// <summary>The kind used last, else the first.</summary>
    public string Kind { get; private set; } = Kinds[0].Kind;

    public bool Rejected { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Made = await core.ReflectionAsync(UserId, cancellationToken).ConfigureAwait(false);
        Done = [.. (await today.DoneSinceAsync(UserId, clock.DayStart, cancellationToken).ConfigureAwait(false)).Reverse()];
        Kind = await core.LastRestAsync(UserId, [.. Kinds.Select(k => k.Kind)], cancellationToken).ConfigureAwait(false) ?? Kind;
    }

    /// <summary>The answer alone, sent by routine.js when the rest begins, so it is safe should the phone go dark.</summary>
    public async Task<IActionResult> OnPostSaveAsync([FromForm] string? made, CancellationToken cancellationToken)
        => await core.SaveReflectionAsync(UserId, made, cancellationToken).ConfigureAwait(false) ? new NoContentResult() : BadRequest();

    /// <summary>The way without scripts: keep the answer and close the day.</summary>
    public async Task<IActionResult> OnPostCloseAsync([FromForm] string? made, CancellationToken cancellationToken)
    {
        if (!await core.SaveReflectionAsync(UserId, made, cancellationToken).ConfigureAwait(false))
        {
            Rejected = true;
            Done = [.. (await today.DoneSinceAsync(UserId, clock.DayStart, cancellationToken).ConfigureAwait(false)).Reverse()];
            return Page();
        }

        await core.CloseAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    /// <summary>The end of the rest: keeps the session and closes the day. The answer comes along in case it did not arrive before.</summary>
    public async Task<IActionResult> OnPostRestedAsync([FromForm] string? kind, [FromForm] int seconds, [FromForm] string? made, CancellationToken cancellationToken)
    {
        await core.SaveReflectionAsync(UserId, made, cancellationToken).ConfigureAwait(false);
        await rest.LogAsync(UserId, kind, seconds, cancellationToken).ConfigureAwait(false);
        await core.CloseAsync(UserId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }
}
