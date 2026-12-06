using Life.Web.Auth;
using Life.Web.Bearings;
using Life.Web.Compass;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The big location assessment: three stages and what the person took over from them.</summary>
public sealed class BearingsModel(BearingRepository bearings, CompassRepository compass) : PageModel
{
    public IReadOnlySet<int> Done { get; private set; } = new HashSet<int>();

    public int? Next { get; private set; }

    public Bearing Bearing { get; private set; } = new(null, "", "", "", "");

    public CompassState State { get; private set; } = new(null, "", null, new Dictionary<string, int>());

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var userId = HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;
        Done = await bearings.DoneAsync(userId, cancellationToken).ConfigureAwait(false);
        Next = BearingRules.NextStage(Done);
        Bearing = await bearings.BearingAsync(userId, cancellationToken).ConfigureAwait(false);
        State = await compass.StateAsync(userId, cancellationToken).ConfigureAwait(false);
    }
}
