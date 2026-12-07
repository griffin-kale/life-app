using Life.Web.Auth;
using Life.Web.Checkins;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// Morning and evening share one shape: one scale to tap, the open tasks of Today to keep or hand back, then the day starts or closes.
/// The person decides about every task; nothing is moved that they did not choose.
/// </summary>
public abstract class DayCheckinModel(CheckinRepository checkins, TodayRepository today, ItemRepository items, BerlinClock clock) : PageModel
{
    protected static readonly string[] Targets = ["today", "week", "parked"];

    public IReadOnlyList<TodayItem> Open { get; private set; } = [];

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Answers { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();

    public bool Done { get; private set; }

    public string? Message { get; private set; }

    protected abstract string Kind { get; }

    protected Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var state = await checkins.StateAsync(UserId, cancellationToken).ConfigureAwait(false);
        Done = Kind == "morning" ? state.MorningDone : state.EveningDone;
        Open = await today.OpenAsync(UserId, cancellationToken).ConfigureAwait(false);
        await LoadExtraAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What a page shows beyond the shared shape.</summary>
    protected virtual Task LoadExtraAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>What a page stores beyond the check-in, once the check-in is saved.</summary>
    protected virtual Task SaveExtraAsync(IReadOnlyDictionary<string, IReadOnlyList<string>> form, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var form = Request.Form.ToDictionary(f => f.Key, f => (IReadOnlyList<string>)[.. f.Value.Select(v => v ?? "")]);
        if (!await checkins.SaveAsync(UserId, Kind, form, cancellationToken).ConfigureAwait(false))
        {
            Message = "Tipp zuerst die Frage oben an.";
            Answers = form;
            Open = await today.OpenAsync(UserId, cancellationToken).ConfigureAwait(false);
            await LoadExtraAsync(cancellationToken).ConfigureAwait(false);
            return Page();
        }

        await SaveExtraAsync(form, cancellationToken).ConfigureAwait(false);

        // Only tasks that stand on Today right now, and only the two piles offered. Everything else in the form is ignored.
        var open = await today.OpenAsync(UserId, cancellationToken).ConfigureAwait(false);
        foreach (var item in open)
        {
            var target = form.TryGetValue("move_" + item.Id.ToString("D"), out var chosen) && chosen.Count > 0 ? chosen[0] : "today";
            if (target is "week" or "parked")
            {
                await items.MoveToPileAsync(UserId, item.Id, target, clock.Today, cancellationToken).ConfigureAwait(false);
            }
        }

        if (form.TryGetValue("first", out var first) && first.Count > 0 && Guid.TryParse(first[0], out var firstId) && open.Any(i => i.Id == firstId))
        {
            await items.PutFirstAsync(UserId, firstId, cancellationToken).ConfigureAwait(false);
        }

        // The coach writes the sentence of the day in the background; its page shows it as soon as it is there.
        await HttpContext.RequestServices.GetRequiredService<Life.Web.Coach.CoachRepository>().RequestDayAsync(UserId, Kind, cancellationToken).ConfigureAwait(false);
        return RedirectToPage("/Coach");
    }
}

public sealed class MorningModel(CheckinRepository checkins, TodayRepository today, ItemRepository items, BerlinClock clock) : DayCheckinModel(checkins, today, items, clock)
{
    protected override string Kind => "morning";
}
