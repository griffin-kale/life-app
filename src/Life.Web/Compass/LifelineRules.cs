using Life.Web.Projects;

namespace Life.Web.Compass;

public sealed record LifelineLevel(string Code, string Name, string Question, string Help, string Span);

public sealed record LifelineEntry(LifelineLevel Level, string Goal, string Work);

/// <summary>
/// Lifeline: from the goal in twenty years down to the week. Every level carries the next.
/// Per level one goal and, optionally, what work adds to it. Pure, without a database.
/// </summary>
public static class LifelineRules
{
    public const int MaxGoal = 300;
    public const int MaxWork = 200;

    public static readonly IReadOnlyList<LifelineLevel> Levels =
    [
        new("twenty", "20 Jahre", "Wie sieht dein Leben in 20 Jahren aus?", "Ein, zwei Sätze. Wo wohnst du, wie verbringst du deine Tage, wer ist um dich?", "in zwanzig Jahren"),
        new("five", "5 Jahre", "Was steht in fünf Jahren, damit das möglich wird?", "Das Fundament: Geld, Ort, Können, Menschen.", "in fünf Jahren"),
        new("year", "Dieses Jahr", "Was schaffst du in den nächsten zwölf Monaten?", "Ein Ergebnis, das du am Jahresende abhaken kannst.", "in zwölf Monaten"),
        new("season", "Saison", "Was schaffst du in den nächsten zwölf Wochen?", "Höchstens drei Dinge. Eins reicht.", "in zwölf Wochen"),
        new("week", "Woche", "Was machst du diese Woche dafür?", "So konkret, dass du am Montag anfangen kannst.", "in dieser Woche"),
    ];

    public static LifelineLevel? Find(string? code) => Levels.FirstOrDefault(l => l.Code == code);

    public static string CleanGoal(string? input) => ProjectRules.Clean(input, MaxGoal);

    public static string CleanWork(string? input) => ProjectRules.Clean(input, MaxWork);

    /// <summary>All five levels in fixed order, missing ones empty. Unknown rows fall away.</summary>
    public static IReadOnlyList<LifelineEntry> From(IEnumerable<(string Level, string Goal, string Work)> rows)
    {
        var known = rows.ToList();
        return [.. Levels.Select(level =>
        {
            var row = known.FirstOrDefault(r => r.Level == level.Code);
            return new LifelineEntry(level, CleanGoal(row.Goal), CleanWork(row.Work));
        })];
    }

    /// <summary>Claude's suggestion: one goal sentence, nothing else. Too short means no suggestion.</summary>
    public static string? CheckSuggestion(string? goal) => CleanGoal(goal) is { Length: >= 3 } clean ? clean : null;
}

/// <summary>Where the person stands: five areas of life, five steps to tap, stored on the scale 2 to 10.</summary>
public static class CompassRules
{
    public static readonly IReadOnlyList<(int Value, string Name)> Scale =
        [(2, "Sehr schwach"), (4, "Schwach"), (6, "Geht so"), (8, "Gut"), (10, "Sehr gut")];

    public static readonly IReadOnlyList<(string Code, string Name, string Question)> LifeAreas =
    [
        ("body", "Körper", "Wie fit und erholt fühlst du dich?"),
        ("rest", "Ruhe", "Wie klar ist dein Kopf gerade?"),
        ("people", "Menschen", "Wie verbunden fühlst du dich mit den Menschen, die dir wichtig sind?"),
        ("money", "Geld", "Wie entspannt bist du beim Thema Geld?"),
        ("time", "Zeit", "Wie sehr bestimmst du gerade selbst über deine Stunden?"),
    ];

    public const int YearlyDays = 365;

    public static bool IsScaleValue(int value) => Scale.Any(s => s.Value == value);

    /// <summary>"Körper: zu wenig Schlaf" or just "Körper".</summary>
    public static string BottleneckLine(string area, string text) => text.Length > 0 ? ProjectRules.AreaName(area) + ": " + text : ProjectRules.AreaName(area);

    /// <summary>New when the person never went through it, yearly when the last time is a year ago.</summary>
    public static string? OnboardingDue(DateOnly? done, DateOnly today)
        => done is not { } day ? "new" : today.DayNumber - day.DayNumber >= YearlyDays ? "yearly" : null;
}
