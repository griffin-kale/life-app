namespace Life.Web.Bearings;

/// <summary>Totals over all time (and the eight weeks of the compass) that the milestones look at.</summary>
public sealed record MilestoneTotals(
    int Strength,
    int RestMinutes,
    int Evenings,
    int WeekCheckins,
    int? BestWho,
    int LeverDone,
    int WeeksAllClosed,
    int WeeksPotsWithin,
    int MoneyStep,
    int BestProteinWeek);

public sealed record Milestone(string Code, string Name, string How, string Area, Func<MilestoneTotals, bool> Reached);

/// <summary>A milestone as the page shows it: reached on a day, or still open with how to get there.</summary>
public sealed record MilestoneState(Milestone Milestone, DateOnly? ReachedOn);

/// <summary>
/// Milestones of the compass (Life 0.40): reached once, kept for good, the day they were first seen is their date.
/// Pure, so tests check every rule directly.
/// </summary>
public static class MilestoneRules
{
    public static readonly IReadOnlyList<Milestone> All =
    [
        new("kraft1", "Erste Krafteinheit", "Eine Krafteinheit abschließen", "body", t => t.Strength >= 1),
        new("kraft10", "Zehn Krafteinheiten", "Zehn Einheiten insgesamt", "body", t => t.Strength >= 10),
        new("kraft50", "Fünfzig Krafteinheiten", "Fünfzig Einheiten insgesamt", "body", t => t.Strength >= 50),
        new("protein", "Protein-Woche", "An fünf Tagen einer Woche das Protein-Ziel erreichen", "body", t => t.BestProteinWeek >= 5),
        new("ruhe100", "100 Minuten Ruhe", "Zusammen 100 Minuten Stille, Atem, NSDR oder Wim Hof", "rest", t => t.RestMinutes >= 100),
        new("ruhe1000", "1.000 Minuten Ruhe", "Zusammen 1.000 Minuten", "rest", t => t.RestMinutes >= 1000),
        new("abend30", "30 Abende", "30 Mal die Abendfragen beantworten", "rest", t => t.Evenings >= 30),
        new("who60", "Gut im Wind", "WHO-5 über 60", "rest", t => t.BestWho > 60),
        new("engpass25", "Engpass-Brecher", "25 Aufgaben mit hohem Hebel erledigen", "time", t => t.LeverDone >= 25),
        new("bogen4", "Vier Wochenrückblicke", "Vier Wochenstarts ausfüllen", "time", t => t.WeekCheckins >= 4),
        new("toepfe", "Woche im Rahmen", "Eine ganze Woche, in der alle Töpfe im Rahmen bleiben", "money", t => t.WeeksPotsWithin >= 1),
        new("notgroschen", "Erster Notgroschen", "Stufe 3 im Geld-Plan schaffen", "money", t => t.MoneyStep > 3),
        new("perfekt", "Perfekte Woche", "Alle fünf Ringe in einer Woche schließen", "all", t => t.WeeksAllClosed >= 1),
    ];

    /// <summary>Codes reached now that were not reached before. Nothing is ever taken back.</summary>
    public static IReadOnlyList<string> NewlyReached(IReadOnlySet<string> before, MilestoneTotals totals)
        => [.. All.Where(m => !before.Contains(m.Code) && m.Reached(totals)).Select(m => m.Code)];

    public static string AreaName(string area) => area == "all" ? "Alle Ringe" : Life.Web.Projects.ProjectRules.AreaName(area);
}
