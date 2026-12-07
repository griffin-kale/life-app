using Life.Web.Auth;
using Life.Web.Body;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>Today's meals and protein. A meal by sentence (Claude estimates ranges) or by barcode number (Open Food Facts).</summary>
public sealed class FoodModel(BodyRepository body, BerlinClock clock) : PageModel
{
    public FoodDay Day { get; private set; } = new([], 0, 0, 0, 0, FoodRules.ProteinGoal(null), null);

    public string Meal { get; private set; } = "snack";

    public string? Message { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => await LoadAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostTextAsync([FromForm] string? text, [FromForm] string? meal, CancellationToken cancellationToken)
    {
        if (await body.AddByTextAsync(UserId, text, meal, cancellationToken).ConfigureAwait(false) is null)
        {
            Message = "Schreib in ein paar Worten, was du gegessen hast.";
            await LoadAsync(cancellationToken).ConfigureAwait(false);
            return Page();
        }

        return RedirectToPage("/Food");
    }

    public async Task<IActionResult> OnPostBarcodeAsync([FromForm] string? ean, [FromForm] string? grams, [FromForm] string? meal, CancellationToken cancellationToken)
    {
        if (await body.AddByBarcodeAsync(UserId, ean, grams, meal, cancellationToken).ConfigureAwait(false) is { } error)
        {
            Message = error;
            await LoadAsync(cancellationToken).ConfigureAwait(false);
            return Page();
        }

        return RedirectToPage("/Food");
    }

    public async Task<IActionResult> OnPostRemoveAsync([FromForm] Guid id, CancellationToken cancellationToken)
    {
        await body.RemoveMealAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Food");
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Day = await body.FoodDayAsync(UserId, cancellationToken).ConfigureAwait(false);
        Meal = FoodRules.MealFor(clock.MinuteOfDay);
    }
}
