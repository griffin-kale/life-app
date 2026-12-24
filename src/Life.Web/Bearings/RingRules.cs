using System.Globalization;
using Life.Web.Compass;

namespace Life.Web.Bearings;

public sealed record RingPart(string Name, double Actual, double Goal, string Unit = "");

/// <summary>What happened in one week, as counts. Everything Life knows so far; body, money and people get more parts once those modules exist.</summary>
public sealed record WeekData(
    int Done, int DoneSocial, int FocusMinutes, int Mornings, int Evenings,
    IReadOnlyDictionary<string, (int Prescribed, int Done)> LifeTasks)
{
    /// <summary>Days with strength training, against the sessions a week the plan asks for. Zero goal: no plan yet, the part falls away.</summary>
    public int StrengthDays { get; init; }

    public int StrengthGoal { get; init; }

    public int Zone2Minutes { get; init; }

    public int Intervals { get; init; }

    /// <summary>Days with a meal recorded, and among them the days that reached the protein goal. Without meals the part falls away.</summary>
    public int MealDays { get; init; }

    public int ProteinDays { get; init; }

    /// <summary>Nights WHOOP measured, and among them the nights with at least seven hours of sleep. Without WHOOP the part falls away.</summary>
    public int SleepNights { get; init; }

    public int GoodNights { get; init; }

    /// <summary>Minutes of rest sessions (silence, breathing, NSDR, Wim Hof, winding down).</summary>
    public int RestMinutes { get; init; }

    /// <summary>Weekly money pots that week, and among them the ones that stayed within their frame. Without pots the part falls away.</summary>
    public int Pots { get; init; }

    public int PotsWithin { get; init; }

    /// <summary>People in the list. With none the people parts fall away.</summary>
    public int People { get; init; }

    public int PeopleMinutes { get; init; }

    public int PeopleContacted { get; init; }
}

public sealed record WeekRings(DateOnly Monday, IReadOnlyDictionary<string, IReadOnlyList<RingPart>> Parts, IReadOnlyDictionary<string, double?> Rings, IReadOnlyDictionary<string, int?> Feeling)
{
    public bool AllClosed => CompassRules.LifeAreas.All(a => Rings[a.Code] >= 1);
}

public sealed record Level(int Number, int Points, int ToNext, double Share);

/// <summary>
/// The compass: five rings, one per area of life. A ring is the mean of its parts, each at most 100 percent; parts without data fall away.
/// Points count per week, never per day: a missed unit costs nothing. Pure, without a database.
/// </summary>
public static class RingRules
{
    public const int Weeks = 8;

    /// <summary>Minutes of zone 2 that make the part of a week full.</summary>
    public const int Zone2Goal = 180;

    public static double? Ring(IEnumerable<RingPart> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var shares = parts.Where(p => p.Goal > 0 && double.IsFinite(p.Actual)).Select(p => Math.Clamp(p.Actual / p.Goal, 0, 1)).ToList();
        return shares.Count == 0 ? null : shares.Average();
    }

    /// <summary>Level n from 100 × (n − 1)² points on. A full ring brings 100 points per week.</summary>
    public static Level LevelFor(double points)
    {
        var safe = Math.Max(0, points);
        var number = (int)Math.Floor(Math.Sqrt(safe / 100)) + 1;
        var from = 100.0 * (number - 1) * (number - 1);
        var to = 100.0 * number * number;
        return new Level(number, (int)Math.Round(safe), (int)Math.Round(to - safe), (safe - from) / (to - from));
    }

    /// <summary>The parts of each ring in one week. <paramref name="projectHours"/> is the sum of hours per week of the active projects.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<RingPart>> Parts(WeekData week, decimal projectHours)
    {
        ArgumentNullException.ThrowIfNull(week);
        RingPart[] Life(string area) => week.LifeTasks.TryGetValue(area, out var tasks) && tasks.Prescribed > 0 ? [new RingPart("Leben-Aufgaben", tasks.Done, tasks.Prescribed)] : [];
        return new Dictionary<string, IReadOnlyList<RingPart>>
        {
            ["time"] =
            [
                new("Erledigte Aufgaben", week.Done, 10),
                .. projectHours > 0 ? [new RingPart("Fokus für die Projekte", Math.Round(week.FocusMinutes / 60.0, 1), (double)projectHours, "h")] : Array.Empty<RingPart>(),
                .. Life("time"),
            ],
            ["people"] =
            [
                new("Erledigtes für Menschen", week.DoneSocial, 3),
                .. week.People > 0
                    ? [new RingPart("Zeit mit Menschen", Math.Round(week.PeopleMinutes / 60.0, 1), global::Life.Web.People.PeopleRules.WeekHours, "h"), new RingPart("Menschen kontaktiert", week.PeopleContacted, Math.Min(5, week.People))]
                    : Array.Empty<RingPart>(),
                .. Life("people"),
            ],
            ["rest"] =
            [
                new("Ruhe", week.RestMinutes, global::Life.Web.Rest.RestRules.WeekGoalMinutes, "Min"),
                new("Morgen-Check-ins", week.Mornings, 5), new("Abend-Check-ins", week.Evenings, 5),
                .. week.SleepNights > 0 ? [new RingPart("Nächte mit 7 Stunden", week.GoodNights, 5)] : Array.Empty<RingPart>(),
                .. Life("rest"),
            ],
            ["body"] =
            [
                .. week.StrengthGoal > 0 ? [new RingPart("Kraft", week.StrengthDays, week.StrengthGoal), new RingPart("Zone 2", week.Zone2Minutes, Zone2Goal, "Min"), new RingPart("Intervalle", week.Intervals, 1)] : Array.Empty<RingPart>(),
                .. week.MealDays > 0 ? [new RingPart("Tage mit Protein-Ziel", week.ProteinDays, 5)] : Array.Empty<RingPart>(),
                .. Life("body"),
            ],
            ["money"] = [.. week.Pots > 0 ? [new RingPart("Töpfe im Rahmen", week.PotsWithin, week.Pots)] : Array.Empty<RingPart>(), .. Life("money")],
        };
    }

    public static WeekRings For(DateOnly monday, WeekData week, decimal projectHours, IReadOnlyDictionary<string, int?> feeling)
    {
        var parts = Parts(week, projectHours);
        return new WeekRings(monday, parts, parts.ToDictionary(p => p.Key, p => Ring(p.Value)), feeling);
    }

    /// <summary>Points per area over the weeks: 100 for a full ring.</summary>
    public static IReadOnlyDictionary<string, Level> Levels(IEnumerable<WeekRings> weeks)
    {
        var list = weeks.ToList();
        return CompassRules.LifeAreas.ToDictionary(a => a.Code, a => LevelFor(list.Sum(w => (w.Rings[a.Code] ?? 0) * 100)));
    }

    public static Level Total(IEnumerable<WeekRings> weeks)
    {
        var list = weeks.ToList();
        return LevelFor(CompassRules.LifeAreas.Sum(a => list.Sum(w => (w.Rings[a.Code] ?? 0) * 100)) / CompassRules.LifeAreas.Count);
    }

    /// <summary>"7 von 10", "2,5 von 4 h".</summary>
    public static string PartLine(RingPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        var german = CultureInfo.GetCultureInfo("de-DE");
        var unit = part.Unit.Length > 0 ? " " + part.Unit : "";
        return $"{part.Actual.ToString("0.#", german)} von {part.Goal.ToString("0.#", german)}{unit}";
    }

    /// <summary>The circle's dash for a ring of radius 16: length of the filled part and of the whole.</summary>
    public static string Dash(double? ring)
    {
        var whole = 2 * Math.PI * 16;
        return string.Create(CultureInfo.InvariantCulture, $"{whole * Math.Clamp(ring ?? 0, 0, 1):0.##} {whole:0.##}");
    }

    public static string Percent(double? ring) => ring is { } value ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value * 100):0} %") : "–";

    /// <summary>Cell class for the row of eight weeks.</summary>
    public static string Cell(double? ring) => ring switch
    {
        null => "none",
        >= 1 => "full",
        >= 0.5 => "counts",
        > 0 => "some",
        _ => "missed",
    };
}
