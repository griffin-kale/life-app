using Life.Web.Auth;
using Life.Web.Core;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The Ponyhof list: one list for every idea. Adding works at any time, deciding only in the hour on Sunday.</summary>
public sealed class PonyhofModel(SundayRepository sunday) : PageModel
{
    public IReadOnlyList<SomedayItem> Items { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
        => Items = await sunday.SomedayAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, cancellationToken).ConfigureAwait(false);
}
