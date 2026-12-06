using System.Globalization;
using Life.Web.Auth;
using Life.Web.Projects;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

public sealed class ProjectModel(ProjectRepository projects) : PageModel
{
    public Project Project { get; private set; } = new();

    public IReadOnlyList<Project> ActiveOthers { get; private set; } = [];

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
        => await LoadAsync(id, cancellationToken).ConfigureAwait(false) ? Page() : NotFound();

    public Task<IActionResult> OnPostSaveAsync(Guid id, [FromForm] string? name, [FromForm] string? nextStep, [FromForm] string? hours, [FromForm] int? percent, CancellationToken cancellationToken)
    {
        // Germans type "3,5": the comma is a decimal sign here, never a thousands separator.
        var parsed = decimal.TryParse((hours ?? "").Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var h) ? h : -1;
        return ApplyAsync(id, () => projects.ChangeAsync(UserId, id, new ProjectChange(Name: name, NextStep: nextStep ?? "", HoursPerWeek: parsed, Percent: percent), cancellationToken), cancellationToken);
    }

    public Task<IActionResult> OnPostStatusAsync(Guid id, [FromForm] string? status, CancellationToken cancellationToken)
        => ApplyAsync(id, () => projects.ChangeAsync(UserId, id, new ProjectChange(Status: status ?? ""), cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostSwapAsync(Guid id, [FromForm] Guid outId, [FromForm] string? outTo, CancellationToken cancellationToken)
        => ApplyAsync(id, () => projects.SwapAsync(UserId, id, outId, outTo, cancellationToken), cancellationToken);

    private async Task<IActionResult> ApplyAsync(Guid id, Func<Task<bool>> change, CancellationToken cancellationToken)
    {
        try
        {
            return await change().ConfigureAwait(false) ? RedirectToPage("/Project", new { id }) : NotFound();
        }
        catch (ProjectRuleException rule)
        {
            Message = rule.Message;
            return await LoadAsync(id, cancellationToken).ConfigureAwait(false) ? Page() : NotFound();
        }
    }

    private async Task<bool> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var all = await projects.ListAsync(UserId, cancellationToken).ConfigureAwait(false);
        if (all.FirstOrDefault(p => p.Id == id) is not { } project)
        {
            return false;
        }

        Project = project;
        ActiveOthers = [.. all.Where(p => p.Status == "active" && p.Id != id)];
        return true;
    }
}
