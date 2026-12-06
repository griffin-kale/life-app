using System.Globalization;
using Life.Web.Auth;
using Life.Web.Projects;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>At most three active projects. A fourth starts parked and comes in by swapping.</summary>
public sealed class ProjectsModel(ProjectRepository projects) : PageModel
{
    public IReadOnlyList<Project> Active { get; private set; } = [];

    public IReadOnlyList<Project> Others { get; private set; } = [];

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public Task OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync([FromForm] string? name, [FromForm] string? area, [FromForm] string? hours, CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var parsed = decimal.TryParse(hours, NumberStyles.Number, CultureInfo.InvariantCulture, out var h) ? h : (decimal?)null;
            var id = await projects.CreateAsync(UserId, name, area, parsed, null, active: Active.Count < ProjectRules.Limit, cancellationToken).ConfigureAwait(false);
            return RedirectToPage("/Project", new { id });
        }
        catch (ProjectRuleException rule)
        {
            Message = rule.Message;
            return Page();
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var all = await projects.ListAsync(UserId, cancellationToken).ConfigureAwait(false);
        Active = [.. all.Where(p => p.Status == "active")];
        Others = [.. all.Where(p => p.Status != "active")];
    }
}
