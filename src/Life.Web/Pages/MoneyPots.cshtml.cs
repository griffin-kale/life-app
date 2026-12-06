using Life.Web.Auth;
using Life.Web.Money;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Pots: weekly frames, savings goals and pocket money. Each set up with a name and an amount.</summary>
public sealed class MoneyPotsModel(MoneyRepository money) : PageModel
{
    public MoneyOverview Overview { get; private set; } = null!;

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => Overview = await money.OverviewAsync(UserId, cancellationToken).ConfigureAwait(false);

    public Task<IActionResult> OnPostAddAsync([FromForm] string? kind, [FromForm] string? name, [FromForm] string? amount, [FromForm] string? balance, CancellationToken cancellationToken)
        => ApplyAsync(() => money.AddPotAsync(UserId, kind, name, amount, balance, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostBalanceAsync([FromForm] Guid id, [FromForm] string? balance, CancellationToken cancellationToken)
        => ApplyAsync(async () => await money.SetBalanceAsync(UserId, id, balance, cancellationToken).ConfigureAwait(false) == 1 ? null : "Trag einen Betrag ein, zum Beispiel 1.200.", cancellationToken);

    public Task<IActionResult> OnPostRemoveAsync([FromForm] Guid id, CancellationToken cancellationToken)
        => ApplyAsync(async () => { await money.RemovePotAsync(UserId, id, cancellationToken).ConfigureAwait(false); return null; }, cancellationToken);

    private async Task<IActionResult> ApplyAsync(Func<Task<string?>> action, CancellationToken cancellationToken)
    {
        Message = await action().ConfigureAwait(false);
        if (Message is null)
        {
            return RedirectToPage("/MoneyPots");
        }

        Overview = await money.OverviewAsync(UserId, cancellationToken).ConfigureAwait(false);
        return Page();
    }
}
