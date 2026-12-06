using Life.Web.Auth;
using Life.Web.Checkins;
using Life.Web.Coach;
using Life.Web.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

/// <summary>
/// The coach: Life's warnings, the sentence of the day after a check-in, today's conversation and what the coach remembers.
/// Plain forms; an answer takes a few seconds because the page waits for Claude.
/// </summary>
public sealed class CoachModel(CoachRepository coach, CheckinRepository checkins, BerlinClock clock) : PageModel
{
    public static readonly IReadOnlyList<string> Prompts = ["Was jetzt?", "Ich bin müde"];

    public CoachView View { get; private set; } = new([], null, null, [], []);

    /// <summary>From five in the evening the evening's look back counts, before that the morning's sentence.</summary>
    public CoachDay? Day { get; private set; }

    public string? DueCheckin { get; private set; }

    private Guid UserId => HttpContext.Features.GetRequiredFeature<CurrentUser>().Id;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        View = await coach.ViewAsync(UserId, cancellationToken).ConfigureAwait(false);
        Day = clock.MinuteOfDay >= 17 * 60 && View.Evening is not null ? View.Evening : View.Morning ?? View.Evening;
        var state = await checkins.StateAsync(UserId, cancellationToken).ConfigureAwait(false);
        DueCheckin = CheckinRules.DueNow(clock.MinuteOfDay, state.MorningDone, state.EveningDone);
    }

    public async Task<IActionResult> OnPostChatAsync(string? message, bool expert, CancellationToken cancellationToken)
    {
        await coach.ChatAsync(UserId, message, expert, cancellationToken).ConfigureAwait(false);
        return Redirect("/coach#chat-end");
    }

    public async Task<IActionResult> OnPostForgetAsync(Guid id, CancellationToken cancellationToken)
    {
        await coach.RemoveNoteAsync(UserId, id, cancellationToken).ConfigureAwait(false);
        return Redirect("/coach#notes");
    }
}
