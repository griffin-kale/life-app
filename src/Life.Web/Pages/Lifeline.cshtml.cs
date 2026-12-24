using Life.Web.Auth;
using Life.Web.Compass;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>One level of the lifeline, one question per screen. Claude only suggests; a suggestion counts when the person saves it.</summary>
public sealed class LifelineModel(CompassRepository compass) : PageModel
{
    public LifelineEntry Entry { get; private set; } = new(LifelineRules.Levels[0], "", "");

    public string? Suggestion { get; private set; }

    public bool NoSuggestion { get; private set; }

    public bool CanSuggest { get; private set; }

    /// <summary>Only the fixed words "onboarding" and "today" are known. Anything else leads back to Leben.</summary>
    [BindProperty(SupportsGet = true)]
    public string? From { get; set; }

    public bool FromOnboarding => From == "onboarding";

    public string BackUrl => FromOnboarding ? "/onboarding" : From == "today" ? "/" : "/leben";

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task<IActionResult> OnGetAsync(string level, CancellationToken cancellationToken)
        => await LoadAsync(level, cancellationToken).ConfigureAwait(false) ? Page() : NotFound();

    public async Task<IActionResult> OnPostSaveAsync(string level, [FromForm] string? goal, [FromForm] string? work, CancellationToken cancellationToken)
        => await compass.SaveLevelAsync(UserId, level, goal, work, cancellationToken).ConfigureAwait(false) ? Redirect(BackUrl) : NotFound();

    public async Task<IActionResult> OnPostSuggestAsync(string level, CancellationToken cancellationToken)
    {
        if (!await LoadAsync(level, cancellationToken).ConfigureAwait(false))
        {
            return NotFound();
        }

        Suggestion = await compass.SuggestAsync(UserId, level, cancellationToken).ConfigureAwait(false);
        NoSuggestion = Suggestion is null;
        return Page();
    }

    private async Task<bool> LoadAsync(string level, CancellationToken cancellationToken)
    {
        var line = await compass.LifelineAsync(UserId, cancellationToken).ConfigureAwait(false);
        if (line.FirstOrDefault(e => e.Level.Code == level) is not { } entry)
        {
            return false;
        }

        Entry = entry;
        CanSuggest = line.TakeWhile(e => e.Level.Code != level).Any(e => e.Goal.Length > 0);
        return true;
    }
}
