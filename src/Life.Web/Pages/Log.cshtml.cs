using Life.Web.Auth;
using Life.Web.Log;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The logbook with search and filters, as a plain GET form. Each entry opens its item page.</summary>
public sealed class LogModel(LogRepository log) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Query { get; set; }

    [BindProperty(SupportsGet = true, Name = "f")]
    public string? Filter { get; set; }

    public IReadOnlyList<LogEntry> Entries { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Filter = LogRepository.Filters.Any(f => f.Code == Filter) ? Filter : "";
        Entries = await log.SearchAsync(HttpContext.Features.GetRequiredFeature<CurrentUser>().Id, Query, Filter, cancellationToken).ConfigureAwait(false);
    }
}
