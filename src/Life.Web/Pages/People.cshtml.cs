using Life.Web.Auth;
using Life.Web.People;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>People: who is due, birthdays in the next two weeks, everyone by circle with a contact in one tap.</summary>
public sealed class PeopleModel(PeopleRepository people) : PageModel
{
    public PeopleOverview Overview { get; private set; } = null!;

    public string? Message { get; private set; }

    [BindProperty(SupportsGet = true, Name = "open")]
    public Guid? Open { get; set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken) => Overview = await people.OverviewAsync(UserId, cancellationToken).ConfigureAwait(false);

    public async Task<IActionResult> OnPostAddAsync([FromForm] string? name, [FromForm] string? circle, CancellationToken cancellationToken)
    {
        Message = await people.AddAsync(UserId, name, circle, cancellationToken).ConfigureAwait(false);
        if (Message is null)
        {
            return RedirectToPage("/People");
        }

        Overview = await people.OverviewAsync(UserId, cancellationToken).ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostContactAsync([FromForm] Guid id, [FromForm] string? choice, CancellationToken cancellationToken)
    {
        await people.ContactAsync(UserId, id, choice, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/People");
    }

    public async Task<IActionResult> OnPostCircleAsync([FromForm] Guid id, [FromForm] string? circle, CancellationToken cancellationToken)
    {
        await people.SetCircleAsync(UserId, id, circle, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/People", new { open = id });
    }

    public async Task<IActionResult> OnPostRhythmAsync([FromForm] Guid id, [FromForm] int days, CancellationToken cancellationToken)
    {
        await people.SetRhythmAsync(UserId, id, days, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/People", new { open = id });
    }

    public async Task<IActionResult> OnPostBirthdayAsync([FromForm] Guid id, [FromForm] DateOnly? birthday, CancellationToken cancellationToken)
    {
        await people.SetBirthdayAsync(UserId, id, birthday, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/People", new { open = id });
    }

    public async Task<IActionResult> OnPostRemoveAsync([FromForm] Guid id, CancellationToken cancellationToken)
    {
        await people.RemoveAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/People");
    }
}
