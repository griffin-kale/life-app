using Life.Web.Auth;
using Life.Web.Compass;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Five areas to tap and the one bottleneck. The ratings stay in Life.</summary>
public sealed class CompassModel(CompassRepository compass) : PageModel
{
    public CompassState State { get; private set; } = new(null, "", null, new Dictionary<string, int>());

    [BindProperty(SupportsGet = true)]
    public string? From { get; set; }

    public bool FromOnboarding => From == "onboarding";

    public string BackUrl => FromOnboarding ? "/onboarding" : "/leben";

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
        => State = await compass.StateAsync(UserId, cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostAsync([FromForm] string? area, [FromForm] string? text, CancellationToken cancellationToken)
    {
        var ratings = new Dictionary<string, int>();
        foreach (var (code, _, _) in CompassRules.LifeAreas)
        {
            if (int.TryParse(Request.Form["rating_" + code], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                ratings[code] = value;
            }
        }

        await compass.SaveRatingsAsync(UserId, ratings, cancellationToken).ConfigureAwait(false);
        await compass.SaveBottleneckAsync(UserId, area, text, cancellationToken).ConfigureAwait(false);
        return Redirect(BackUrl);
    }
}
