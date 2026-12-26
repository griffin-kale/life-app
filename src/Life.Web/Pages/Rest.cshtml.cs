using System.Text.Json;
using Life.Web.Auth;
using Life.Web.Rest;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// Rest: the session runs in the browser (voice, gong, circle) and sends kind and length at the end as a plain form.
/// Without script a session can be entered afterwards.
/// </summary>
public sealed class RestModel(RestRepository rest) : PageModel
{
    public RestWeek Week { get; private set; } = new(0, 0);

    [BindProperty(SupportsGet = true, Name = "done")]
    public string? Done { get; set; }

    public string? Message { get; private set; }

    /// <summary>All cues for every kind and length, read by rest.js.</summary>
    public static string Scripts { get; } = JsonSerializer.Serialize(RestRules.Templates.ToDictionary(
        t => t.Kind,
        t => t.Minutes.ToDictionary(m => m.ToString(System.Globalization.CultureInfo.InvariantCulture), m => RestRules.Script(t.Kind, m).Select(c => new { t = c.Second, text = c.Text }))));

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Done = RestRules.Find(Done)?.Kind;
        Week = await rest.WeekAsync(UserId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The end of a session in the browser.</summary>
    public async Task<IActionResult> OnPostLogAsync([FromForm] string? kind, [FromForm] int seconds, [FromForm] string? from, CancellationToken cancellationToken)
        => await rest.LogAsync(UserId, kind, seconds, cancellationToken).ConfigureAwait(false)
            ? Back(kind, from)
            : await FailAsync("Unter einer Minute zählt Life nicht mit.", cancellationToken).ConfigureAwait(false);

    /// <summary>A session entered afterwards, in minutes.</summary>
    public async Task<IActionResult> OnPostAddAsync([FromForm] string? kind, [FromForm] int minutes, [FromForm] string? from, CancellationToken cancellationToken)
        => minutes is > 0 and <= 180 && await rest.LogAsync(UserId, kind, minutes * 60, cancellationToken).ConfigureAwait(false)
            ? Back(kind, from)
            : await FailAsync("Trag eine Art und die Minuten ein, mindestens eine Minute.", cancellationToken).ConfigureAwait(false);

    /// <summary>Back to where the session began. Both targets are fixed in the code.</summary>
    private RedirectToPageResult Back(string? kind, string? from)
        => from == "sport" ? RedirectToPage("/Sport", new { mode = "ruhe", art = kind, rested = true }) : RedirectToPage("/Rest", new { done = kind });

    private async Task<IActionResult> FailAsync(string message, CancellationToken cancellationToken)
    {
        Message = message;
        Done = null;
        Week = await rest.WeekAsync(UserId, cancellationToken).ConfigureAwait(false);
        return Page();
    }
}
