using Life.Web.Auth;
using Life.Web.Money;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>The step plan with what it needs: income, fixed costs, consumer debts, reserve, savings per month and the buffer.</summary>
public sealed class MoneyPlanModel(MoneyRepository money) : PageModel
{
    public MoneyOverview Overview { get; private set; } = null!;

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => Overview = await money.OverviewAsync(UserId, cancellationToken).ConfigureAwait(false);

    public Task<IActionResult> OnPostItemAsync([FromForm] string? kind, [FromForm] string? name, [FromForm] string? amount, CancellationToken cancellationToken)
        => ApplyAsync(() => money.AddItemAsync(UserId, kind, name, amount, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostRemoveAsync([FromForm] Guid id, CancellationToken cancellationToken)
        => ApplyAsync(async () => { await money.RemoveItemAsync(UserId, id, cancellationToken).ConfigureAwait(false); return null; }, cancellationToken);

    public Task<IActionResult> OnPostProfileAsync([FromForm] string? reserve, [FromForm] string? rate, [FromForm] int months, CancellationToken cancellationToken)
        => ApplyAsync(() => money.SetProfileAsync(UserId, reserve, rate, months, cancellationToken), cancellationToken);

    private async Task<IActionResult> ApplyAsync(Func<Task<string?>> action, CancellationToken cancellationToken)
    {
        Message = await action().ConfigureAwait(false);
        if (Message is null)
        {
            return RedirectToPage("/MoneyPlan");
        }

        Overview = await money.OverviewAsync(UserId, cancellationToken).ConfigureAwait(false);
        return Page();
    }
}
