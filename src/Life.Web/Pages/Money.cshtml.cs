using Life.Web.Auth;
using Life.Web.Money;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Money: a spending in one line, the pots of the week, the last spendings. Plan and pots have their own pages.</summary>
public sealed class MoneyModel(MoneyRepository money) : PageModel
{
    public MoneyOverview Overview { get; private set; } = null!;

    public string? Message { get; private set; }

    public string? Text { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => Overview = await money.OverviewAsync(UserId, cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostSpendAsync([FromForm] string? text, [FromForm] Guid? potId, CancellationToken cancellationToken)
    {
        Message = await money.SpendAsync(UserId, text, potId, cancellationToken).ConfigureAwait(false);
        if (Message is null)
        {
            return RedirectToPage("/Money");
        }

        Text = text;
        Overview = await money.OverviewAsync(UserId, cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync([FromForm] Guid id, CancellationToken cancellationToken)
    {
        await money.DeleteBookingAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Money");
    }
}
