using System.Globalization;
using Life.Web.Auth;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>One level below Today: everything about one item.</summary>
public sealed class ItemModel(ItemRepository items, TodayRepository today, Life.Web.Projects.ProjectRepository projects, BerlinClock clock) : PageModel
{
    private static readonly Dictionary<string, string> CategoryNames = new(StringComparer.Ordinal)
    {
        ["bottleneck"] = "Engpass", ["decision"] = "Entscheidung", ["task"] = "Aufgabe", ["project"] = "Projekt",
        ["private"] = "Privat", ["note"] = "Notiz", ["idea"] = "Idee", ["knowledge"] = "Wissen",
    };

    public ItemDetail Item { get; private set; } = new();

    public IReadOnlyList<Life.Web.Projects.Project> Projects { get; private set; } = [];

    public string? CategoryName => Item.Category is not null && CategoryNames.TryGetValue(Item.Category, out var name) ? name : null;

    public static IReadOnlyList<(string Code, string Name)> PileChoices { get; } =
        [("week", "Diese Woche"), ("delegate", "Delegieren"), ("parked", "Geparkt"), ("drop", "Vielleicht streichen"), ("archived", "Streichen")];

    public string? DueLine
    {
        get
        {
            if (Item.DueOn is not { } due)
            {
                return null;
            }

            var days = due.DayNumber - clock.Today.DayNumber;
            return days switch
            {
                0 => "heute fällig",
                1 => "morgen fällig",
                > 1 => string.Create(CultureInfo.InvariantCulture, $"fällig in {days} Tagen"),
                -1 => "seit gestern überfällig",
                _ => string.Create(CultureInfo.InvariantCulture, $"{-days} Tage überfällig"),
            };
        }
    }

    /// <summary>Only an https address becomes a link on the page. Anything else is never rendered as one.</summary>
    public string? SafeUrl => Uri.TryCreate(Item.Url, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps ? address.AbsoluteUri : null;

    /// <summary>Set after "Auf Heute" found no free place.</summary>
    [BindProperty(SupportsGet = true, Name = "full")]
    public bool Full { get; set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var item = await items.FindAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            return NotFound();
        }

        Item = item;
        Projects = [.. (await projects.ListAsync(UserId, cancellationToken).ConfigureAwait(false)).Where(p => p.Status is "active" or "parked" || p.Id == item.ProjectId)];
        return Page();
    }

    public async Task<IActionResult> OnPostTitleAsync(Guid id, [FromForm] string? title, [FromForm] string? note, CancellationToken cancellationToken)
    {
        var current = await items.FindAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            return NotFound();
        }

        // Only a changed title becomes the person's own. Saving the note alone leaves Claude's wording free to change.
        var clean = ItemText.CleanTitle(title);
        if (clean is not null && !string.Equals(clean, current.Label, StringComparison.Ordinal))
        {
            await items.SetTitleAsync(UserId, id, clean, cancellationToken).ConfigureAwait(false);
        }

        await items.SetNoteAsync(UserId, id, note, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Item", new { id });
    }

    public async Task<IActionResult> OnPostDoneAsync(Guid id, CancellationToken cancellationToken)
    {
        await today.MarkDoneAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index", new { show = "things" });
    }

    public async Task<IActionResult> OnPostReopenAsync(Guid id, CancellationToken cancellationToken)
    {
        await items.ReopenAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Item", new { id });
    }

    public async Task<IActionResult> OnPostMoveAsync(Guid id, [FromForm] int by, CancellationToken cancellationToken)
    {
        await items.MoveAsync(UserId, id, by, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index", new { show = "things" });
    }

    public async Task<IActionResult> OnPostOffTodayAsync(Guid id, CancellationToken cancellationToken)
    {
        await items.TakeOffTodayAsync(UserId, id, clock.Today, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Index", new { show = "things" });
    }

    public async Task<IActionResult> OnPostOnTodayAsync(Guid id, CancellationToken cancellationToken)
    {
        return await items.PutOnTodayAsync(UserId, id, clock.Today, cancellationToken).ConfigureAwait(false)
            ? RedirectToPage("/Index", new { show = "things" })
            : RedirectToPage("/Item", new { id, full = true });
    }

    public async Task<IActionResult> OnPostPileAsync(Guid id, [FromForm] string? pile, CancellationToken cancellationToken)
    {
        if (pile == "archived")
        {
            await items.ArchiveAsync(UserId, id, cancellationToken).ConfigureAwait(false);
            return RedirectToPage(Navigation.IsQuiet(HttpContext) ? "/Ponyhof" : "/Plan");
        }

        await items.MoveToPileAsync(UserId, id, pile ?? "", clock.Today, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Item", new { id });
    }

    public async Task<IActionResult> OnPostProjectAsync(Guid id, [FromForm] Guid? projectId, CancellationToken cancellationToken)
    {
        await projects.AssignItemAsync(UserId, id, projectId, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Item", new { id });
    }

    public async Task<IActionResult> OnPostSortAgainAsync(Guid id, CancellationToken cancellationToken)
    {
        await items.SortAgainAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Item", new { id });
    }
}
