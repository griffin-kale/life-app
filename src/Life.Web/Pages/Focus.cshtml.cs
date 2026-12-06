using Life.Web.Auth;
using Life.Web.Projects;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Focus is its own screen, apart from the overview: project, task, time, pause and sign off. Nothing new comes in here.</summary>
public sealed class FocusModel(FocusRepository focus, TimeProvider time) : PageModel
{
    public FocusBlock? Block { get; private set; }

    public int Seconds { get; private set; }

    public string Clock => ProjectRules.Clock(Seconds);

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Block = await focus.RunningAsync(UserId, cancellationToken).ConfigureAwait(false);
        Seconds = Block is null ? 0 : (int)Block.SecondsAt(time.GetUtcNow());
    }

    public async Task<IActionResult> OnPostStartAsync([FromForm] Guid itemId, CancellationToken cancellationToken)
    {
        await focus.StartAsync(UserId, itemId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Focus");
    }

    public async Task<IActionResult> OnPostPauseAsync(CancellationToken cancellationToken)
    {
        await focus.PauseAsync(UserId, pause: true, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Focus");
    }

    public async Task<IActionResult> OnPostResumeAsync(CancellationToken cancellationToken)
    {
        await focus.PauseAsync(UserId, pause: false, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Focus");
    }

    public async Task<IActionResult> OnPostStopAsync(CancellationToken cancellationToken)
    {
        await focus.StopAsync(UserId, markDone: false, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostDoneAsync(CancellationToken cancellationToken)
    {
        await focus.StopAsync(UserId, markDone: true, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index");
    }
}
