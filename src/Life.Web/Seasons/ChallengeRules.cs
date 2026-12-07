using System.Globalization;
using Life.Web.Projects;

namespace Life.Web.Seasons;

public sealed record Standard(Guid Id, string Name, string Kind);

public sealed record LifeTask(string Area, string Text, bool Done);

public sealed record DayClose(string Note, IReadOnlyList<string> Brakes);

public sealed record Challenge(Guid Id, string Name, DateOnly StartsOn, int Days, int Jokers, IReadOnlyList<Standard> Standards,
    IReadOnlyList<DateOnly> JokerDays, IReadOnlyDictionary<(Guid StandardId, DateOnly Day), int> Marks)
{
    /// <summary>The five life tasks per day, once they were prescribed.</summary>
    public IReadOnlyDictionary<DateOnly, IReadOnlyList<LifeTask>> Life { get; init; } = new Dictionary<DateOnly, IReadOnlyList<LifeTask>>();

    public IReadOnlyDictionary<DateOnly, DayClose> Closed { get; init; } = new Dictionary<DateOnly, DayClose>();

    /// <summary>What was marked by hand. <see cref="Marks"/> adds the focus phases of focus standards, at most 2.</summary>
    public IReadOnlyDictionary<(Guid StandardId, DateOnly Day), int> Hand { get; init; } = new Dictionary<(Guid, DateOnly), int>();

    /// <summary>Fixed blocks of at least 45 minutes per focus standard and day.</summary>
    public IReadOnlyDictionary<(Guid StandardId, DateOnly Day), int> Phases { get; init; } = new Dictionary<(Guid, DateOnly), int>();
}

public sealed record ChallengeOverview(int Counted, int Full, int Past, IReadOnlyList<(string Name, int Days)> Quotas, int LifeDone, IReadOnlyList<(string Name, int Days)> Brakes);

public sealed record DayRating(int Percent, bool Counts, bool Full);

public sealed record GridCell(DateOnly Day, int Number, string State);

/// <summary>
/// Challenge: a fixed number of days with at most three daily standards and five small life tasks.
/// A day counts when every standard has at least its half and all five life tasks are done (Peter, 12.11.2026).
/// Jokers are days off that move the end back by one day each. Pure rules without a database.
/// </summary>
public static class ChallengeRules
{
    public const int MaxStandards = 3;
    public const int MaxName = 40;
    public const int MaxStandardName = 24;

    /// <summary>A joker for the running day only works until ten in the morning, so it never becomes an excuse at night.</summary>
    public const int JokerUntilMinute = 10 * 60;

    public const string OpenMessage = "Es läuft schon eine Challenge. Schließ sie zuerst ab.";
    public const string StandardLimitMessage = "Eine Challenge hat höchstens drei Standards.";

    /// <summary>66 days is how long a habit took on average in Lally et al. 2010.</summary>
    public static readonly IReadOnlyList<int> Lengths = [30, 66, 100];

    public static readonly IReadOnlyList<(int Value, string Name)> MarkChoices = [(0, "Leer"), (1, "Hälfte"), (2, "Voll")];

    /// <summary>A tenth of the days, at least three.</summary>
    public static int JokersFor(int days) => Math.Max(3, (int)Math.Round(days / 10.0, MidpointRounding.AwayFromZero));

    /// <summary>Nothing is 0, the half makes the day 80 percent green, full is 1.</summary>
    public static double Worth(int mark) => mark <= 0 ? 0 : mark == 1 ? 0.8 : 1;

    public static DayRating Rate(IReadOnlyList<int> marks)
    {
        ArgumentNullException.ThrowIfNull(marks);
        if (marks.Count == 0)
        {
            return new DayRating(0, false, false);
        }

        var percent = (int)Math.Round(marks.Average(Worth) * 100, MidpointRounding.AwayFromZero);
        var counts = marks.All(m => m > 0);
        return new DayRating(percent, counts, counts && percent == 100);
    }

    /// <summary>The whole day: the standards give the percent; it counts only with every standard at least half and all five life tasks done.</summary>
    public static DayRating RateDay(Challenge challenge, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        var standards = Rate(MarksOn(challenge, day));
        var counts = standards.Counts && LifeOpen(challenge, day) == 0;
        return new DayRating(standards.Percent, counts, counts && standards.Percent == 100);
    }

    /// <summary>How many life tasks are still open. Without a prescription all five are.</summary>
    public static int LifeOpen(Challenge challenge, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        return challenge.Life.TryGetValue(day, out var tasks) && tasks.Count == LifeTaskRules.Areas.Count ? tasks.Count(t => !t.Done) : LifeTaskRules.Areas.Count;
    }

    /// <summary>What is still missing today, in the person's words.</summary>
    public static IReadOnlyList<string> Missing(Challenge challenge, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        var missing = challenge.Standards.Where(s => challenge.Marks.GetValueOrDefault((s.Id, day)) == 0).Select(s => s.Name).ToList();
        var open = LifeOpen(challenge, day);
        if (open > 0)
        {
            missing.Add(open == 1 ? "1 Leben-Aufgabe" : string.Create(CultureInfo.InvariantCulture, $"{open} Leben-Aufgaben"));
        }

        return missing;
    }

    /// <summary>Counters over the days so far: how many counted, per standard the days with at least the half, life tasks done, what slowed down how often.</summary>
    public static ChallengeOverview Overview(Challenge challenge, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        var soFar = Calendar(challenge.StartsOn, challenge.JokerDays, challenge.Days).Where(d => d <= today).ToList();
        var ratings = soFar.Select(d => RateDay(challenge, d)).ToList();
        var quotas = challenge.Standards.Select(s => (s.Name, soFar.Count(d => challenge.Marks.GetValueOrDefault((s.Id, d)) > 0))).ToList();
        quotas.Add(("Leben 5 von 5", soFar.Count(d => LifeOpen(challenge, d) == 0)));
        var brakes = soFar.SelectMany(d => challenge.Closed.TryGetValue(d, out var close) ? close.Brakes : []).GroupBy(b => b)
            .Select(g => (LifeTaskRules.BrakeName(g.Key), g.Count())).OrderByDescending(b => b.Item2).ThenBy(b => b.Item1, StringComparer.Ordinal).ToList();
        return new ChallengeOverview(ratings.Count(r => r.Counts), ratings.Count(r => r.Full), soFar.Count(d => d < today), quotas,
            soFar.Sum(d => challenge.Life.TryGetValue(d, out var tasks) ? tasks.Count(t => t.Done) : 0), brakes);
    }

    /// <summary>Between one and three names, 2 to 24 characters, none twice. Empty fields fall away.</summary>
    public static IReadOnlyList<string> CheckStandards(IEnumerable<string?> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var clean = names.Select(n => ProjectRules.Clean(n, MaxStandardName)).Where(n => n.Length > 0).ToList();
        if (clean.Count is 0 or > MaxStandards)
        {
            throw new SeasonRuleException("Eine Challenge hat einen bis drei Standards.");
        }

        if (clean.Any(n => n.Length < 2))
        {
            throw new SeasonRuleException("Jeder Standard braucht einen Namen.");
        }

        return clean.Distinct(StringComparer.CurrentCultureIgnoreCase).Count() == clean.Count ? clean : throw new SeasonRuleException("Zwei Standards heißen gleich.");
    }

    /// <summary>The calendar days of the challenge without jokers, in order. Entry i is day i+1.</summary>
    public static IReadOnlyList<DateOnly> Calendar(DateOnly start, IReadOnlyCollection<DateOnly> jokers, int days)
    {
        ArgumentNullException.ThrowIfNull(jokers);
        var result = new List<DateOnly>(days);
        for (var day = start; result.Count < days; day = day.AddDays(1))
        {
            if (!jokers.Contains(day))
            {
                result.Add(day);
            }
        }

        return result;
    }

    public static DateOnly End(DateOnly start, IReadOnlyCollection<DateOnly> jokers, int days) => Calendar(start, jokers, days)[^1];

    /// <summary>Which day of the challenge is today? 0 before the start, on a joker day and after the end.</summary>
    public static int DayNumber(DateOnly start, DateOnly today, IReadOnlyCollection<DateOnly> jokers, int days)
        => Calendar(start, jokers, days).ToList().IndexOf(today) + 1;

    /// <summary>May a joker be set or taken back on this day? Null when it may, otherwise the reason.</summary>
    public static string? JokerError(Challenge challenge, DateOnly day, DateOnly today, int minuteNow, bool set)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        if (day < challenge.StartsOn)
        {
            return "Vor dem Start gibt es keinen Joker.";
        }

        if (day < today)
        {
            return "Für vergangene Tage gibt es keinen Joker.";
        }

        if (day == today && minuteNow >= JokerUntilMinute)
        {
            return "Für heute geht ein Joker nur bis 10 Uhr.";
        }

        if (day > End(challenge.StartsOn, challenge.JokerDays, challenge.Days))
        {
            return "Dieser Tag liegt nach dem Ende der Challenge.";
        }

        if (!set)
        {
            return challenge.JokerDays.Contains(day) ? null : "Dieser Tag ist kein Joker.";
        }

        if (challenge.JokerDays.Contains(day))
        {
            return "Dieser Tag ist schon ein Joker.";
        }

        return challenge.JokerDays.Count >= challenge.Jokers ? "Alle Joker sind vergeben." : null;
    }

    public static IReadOnlyList<int> MarksOn(Challenge challenge, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        return [.. challenge.Standards.Select(s => challenge.Marks.GetValueOrDefault((s.Id, day)))];
    }

    /// <summary>One cell per day: full, counts, missed, today, open. Past days without marks are missed.</summary>
    public static IReadOnlyList<GridCell> Grid(Challenge challenge, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        return [.. Calendar(challenge.StartsOn, challenge.JokerDays, challenge.Days).Select((day, index) =>
        {
            var rating = RateDay(challenge, day);
            var state = day > today ? "open" : rating.Full ? "full" : rating.Counts ? "counts" : day == today ? "today" : "missed";
            return new GridCell(day, index + 1, state);
        })];
    }

    /// <summary>Lines for Claude's prompts: the day number, never a date. Empty before the start, on a joker day and after the end.</summary>
    public static IReadOnlyList<string> ContextLines(Challenge challenge, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        var number = DayNumber(challenge.StartsOn, today, challenge.JokerDays, challenge.Days);
        if (number < 1)
        {
            return [];
        }

        var rating = RateDay(challenge, today);
        return
        [
            string.Create(CultureInfo.InvariantCulture, $"Challenge „{challenge.Name}“: Tag {number} von {challenge.Days}. Tägliche Standards: {string.Join("; ", challenge.Standards.Select(s => s.Name))}, dazu fünf kleine Leben-Aufgaben. Die Hälfte jedes Standards plus alle Leben-Aufgaben, und der Tag zählt."),
            string.Create(CultureInfo.InvariantCulture, $"Heute {rating.Percent} %, ") + (rating.Counts ? "der Tag zählt." : "es fehlt noch: " + string.Join(", ", Missing(challenge, today)) + "."),
        ];
    }
}
