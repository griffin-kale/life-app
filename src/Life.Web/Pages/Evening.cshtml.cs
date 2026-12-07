using Life.Web.Checkins;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Seasons;
using Life.Web.Security;

namespace Life.Web.Pages;

/// <summary>The evening closes the day. On a challenge day it also asks for one sentence and what slowed the day down.</summary>
public sealed class EveningModel(CheckinRepository checkins, TodayRepository today, ItemRepository items, ChallengeRepository challenges, BerlinClock clock) : DayCheckinModel(checkins, today, items, clock)
{
    private readonly BerlinClock berlin = clock;

    /// <summary>The running challenge, when today is one of its days.</summary>
    public Challenge? Running { get; private set; }

    public DayRating Rating { get; private set; } = new(0, false, false);

    public IReadOnlyList<string> Missing { get; private set; } = [];

    public DayClose Close { get; private set; } = new("", []);

    protected override string Kind => "evening";

    protected override async Task LoadExtraAsync(CancellationToken cancellationToken)
    {
        var day = berlin.Today;
        if (await challenges.OpenAsync(UserId, cancellationToken).ConfigureAwait(false) is { } challenge
            && ChallengeRules.DayNumber(challenge.StartsOn, day, challenge.JokerDays, challenge.Days) >= 1)
        {
            Running = challenge;
            Rating = ChallengeRules.RateDay(challenge, day);
            Missing = ChallengeRules.Missing(challenge, day);
            Close = challenge.Closed.TryGetValue(day, out var close) ? close : Close;
        }
    }

    protected override async Task SaveExtraAsync(IReadOnlyDictionary<string, IReadOnlyList<string>> form, CancellationToken cancellationToken)
    {
        // Outside the challenge days this stores nothing.
        await challenges.CloseDayAsync(UserId, form.TryGetValue("note", out var note) && note.Count > 0 ? note[0] : "", form.TryGetValue("brakes", out var brakes) ? brakes : [], cancellationToken).ConfigureAwait(false);
    }
}
