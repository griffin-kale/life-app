using Life.Web.Auth;
using Life.Web.Projects;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace Life.Web.Pages;

/// <summary>
/// Focus is its own screen, apart from the overview. Either the stopwatch of a task (pause, stop, sign off)
/// or a fixed block with break, music and a rating afterwards. Nothing new comes in here.
/// </summary>
public sealed class FocusModel(FocusRepository focus, BerlinClock clock, TimeProvider time) : PageModel
{
    public FocusBlock? Block { get; private set; }

    public int Seconds { get; private set; }

    public BlockPhase Phase { get; private set; }

    public string Clock => ProjectRules.Clock(Seconds);

    public IReadOnlyList<(Guid Id, string Name)> Standards { get; private set; } = [];

    public MusicTestState? Test { get; private set; }

    public string? NextTestMusic { get; private set; }

    public string? Message { get; private set; }

    [BindProperty(SupportsGet = true, Name = "standard")]
    public Guid? StandardId { get; set; }

    [BindProperty(SupportsGet = true, Name = "item")]
    public Guid? ItemId { get; set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public Task OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostStartAsync([FromForm] Guid itemId, CancellationToken cancellationToken)
    {
        await focus.StartAsync(UserId, itemId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Focus");
    }

    /// <summary>Length comes as "25-5", "50-10" or "90-20".</summary>
    public async Task<IActionResult> OnPostBlockAsync([FromForm] string? length, [FromForm] string? music, [FromForm] Guid? standardId, [FromForm] Guid? itemId, CancellationToken cancellationToken)
    {
        var parts = (length ?? "").Split('-');
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Message = parts.Length == 2 && int.TryParse(parts[0], System.Globalization.NumberStyles.None, culture, out var minutes) && int.TryParse(parts[1], System.Globalization.NumberStyles.None, culture, out var pause)
                ? await focus.StartBlockAsync(UserId, itemId, standardId, minutes, pause, music, clock.Today, cancellationToken).ConfigureAwait(false)
                : "Diese Länge gibt es nicht.";
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            Message = "Es läuft schon ein Fokus.";
        }

        if (Message is null)
        {
            return RedirectToPage("/Focus");
        }

        StandardId = standardId;
        ItemId = itemId;
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostEndAsync([FromForm] string? rating, CancellationToken cancellationToken)
    {
        await focus.EndBlockAsync(UserId, string.IsNullOrEmpty(rating) ? null : rating, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Focus");
    }

    public async Task<IActionResult> OnPostTestStartAsync(CancellationToken cancellationToken)
    {
        await focus.StartTestAsync(UserId, clock.Today, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Focus");
    }

    public async Task<IActionResult> OnPostTestEndAsync(CancellationToken cancellationToken)
    {
        await focus.EndTestAsync(UserId, cancellationToken).ConfigureAwait(false);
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

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        Block = await focus.RunningAsync(UserId, cancellationToken).ConfigureAwait(false);
        if (Block is { IsBlock: true })
        {
            (Phase, Seconds) = Block.PhaseAt(now);
            return;
        }

        Seconds = Block is null ? 0 : (int)Block.SecondsAt(now);
        if (Block is null)
        {
            Standards = await focus.FocusStandardsAsync(UserId, cancellationToken).ConfigureAwait(false);
            (Test, NextTestMusic) = await focus.TestAsync(UserId, clock.Today, cancellationToken).ConfigureAwait(false);
        }
    }
}
