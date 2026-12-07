using System.Globalization;
using Life.Web.Projects;

namespace Life.Web.Seasons;

/// <summary>A rule of season or challenge refused the change. The message is German and meant for the person.</summary>
public sealed class SeasonRuleException(string message) : Exception(message);

public sealed record Routine(Guid Id, string Title, string Kind, string? Rating);

public sealed record SeasonGoal(Guid Id, string Area, string Title, int? Target, int Progress, string IfText, string ThenText, IReadOnlyList<Routine> Routines);

public sealed record RoutineSuggestion(IReadOnlyList<string> Routines, string Then);

public sealed record Season(Guid Id, DateOnly StartsOn, DateOnly EndsOn, string Motto, IReadOnlyList<SeasonGoal> Goals);

/// <summary>
/// Season: twelve weeks from a Monday, at most three goals, one per area of life, each with at most three routines.
/// A routine gets one rating per week. Pure rules without a database.
/// </summary>
public static class SeasonRules
{
    public const int Weeks = 12;
    public const int MaxGoals = 3;
    public const int MaxRoutines = 3;
    public const int MaxMotto = 140;
    public const int MaxTitle = 140;
    public const int MaxRoutineTitle = 100;
    public const int MaxIf = 100;
    public const int MaxThen = 140;
    public const int MaxTarget = 100_000;

    public const string GoalLimitMessage = "Eine Saison hat höchstens drei Ziele.";
    public const string RoutineLimitMessage = "Ein Ziel hat höchstens drei Routinen.";
    public const string AreaTakenMessage = "In diesem Lebensbereich gibt es schon ein Ziel.";
    public const string OverlapMessage = "In dieser Zeit läuft schon eine Saison.";

    public static readonly IReadOnlyList<(string Code, string Name)> Kinds = [("calendar", "Termin im Kalender"), ("ritual", "Ritual")];

    public static readonly IReadOnlyList<(string Code, string Name)> Ratings = [("on_course", "Auf Kurs"), ("adjust", "Anpassen"), ("off", "Daneben")];

    public static readonly IReadOnlyList<string> Obstacles = ["Der Tag wird zu voll", "Etwas Dringendes kommt dazwischen", "Ich bin müde oder krank", "Keine Lust"];

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static DateOnly End(DateOnly start) => start.AddDays((Weeks * 7) - 1);

    /// <summary>The Mondays a season may start on: the running week and the three after it.</summary>
    public static IReadOnlyList<DateOnly> StartChoices(DateOnly today) => [.. Enumerable.Range(0, 4).Select(i => Monday(today).AddDays(i * 7))];

    public static string? StartError(DateOnly start, DateOnly today)
        => StartChoices(today).Contains(start) ? null : "Eine Saison startet an einem Montag, frühestens in dieser Woche.";

    /// <summary>0 before the start, 1 to 12 while it runs, 13 once it is over.</summary>
    public static int Week(DateOnly start, DateOnly today)
    {
        var days = today.DayNumber - start.DayNumber;
        return days < 0 ? 0 : Math.Min(Weeks + 1, (days / 7) + 1);
    }

    /// <summary>Named after the middle of the season: November to January is winter.</summary>
    public static string Name(DateOnly start) => start.AddDays(41).Month switch
    {
        12 or 1 or 2 => "Winter",
        <= 5 => "Frühling",
        <= 8 => "Sommer",
        _ => "Herbst",
    };

    public static string DayLine(DateOnly day) => day.ToString("dddd, d. MMMM", German);

    public static string KindOrDefault(string? kind) => Kinds.Any(k => k.Code == kind) ? kind! : "calendar";

    public static bool IsRating(string? rating) => Ratings.Any(r => r.Code == rating);

    public static string RatingName(string code) => Ratings.FirstOrDefault(r => r.Code == code).Name ?? code;

    /// <summary>A target is a whole number from 1 on. Empty or anything else means the goal has no number.</summary>
    public static int? Target(string? input)
        => int.TryParse((input ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= MaxTarget ? number : null;

    public static int Progress(int value) => Math.Clamp(value, 0, MaxTarget);

    /// <summary>"voraus", "im Plan", "dahinter". Null without a target or outside the twelve weeks.</summary>
    public static string? Pace(int progress, int? target, int week)
    {
        if (target is not { } goal || week < 1)
        {
            return null;
        }

        var share = Math.Min(1.0, (double)progress / goal);
        var due = Math.Min(1.0, (double)week / Weeks);
        return share >= due + 0.1 ? "voraus" : share >= due - 0.15 ? "im Plan" : "dahinter";
    }

    /// <summary>"Wenn der Tag zu voll wird, dann gehe ich zehn Minuten." Empty when one half is missing.</summary>
    public static string IfThen(string ifText, string thenText)
    {
        var when = StripLead(ifText, "wenn ");
        var then = StripLead(thenText, "dann ").TrimEnd('.');
        return when.Length == 0 || then.Length == 0 ? "" : $"Wenn {LowerFirst(when)}, dann {LowerFirst(then)}.";
    }

    /// <summary>One line under a goal: "3 von 10 · im Plan · 2 Routinen".</summary>
    public static string GoalLine(SeasonGoal goal, int week)
    {
        ArgumentNullException.ThrowIfNull(goal);
        var parts = new List<string> { ProjectRules.AreaName(goal.Area) };
        if (goal.Target is { } target)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{goal.Progress} von {target}"));
        }

        if (Pace(goal.Progress, goal.Target, week) is { } pace && week <= Weeks)
        {
            parts.Add(pace);
        }

        if (goal.Routines.Count > 0)
        {
            parts.Add(goal.Routines.Count == 1 ? "1 Routine" : string.Create(CultureInfo.InvariantCulture, $"{goal.Routines.Count} Routinen"));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Lines for Claude's prompts: only the week of the season, never a date. Empty outside the twelve weeks.</summary>
    public static IReadOnlyList<string> ContextLines(Season season, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(season);
        var week = Week(season.StartsOn, today);
        if (week is < 1 or > Weeks)
        {
            return [];
        }

        return
        [
            string.Create(CultureInfo.InvariantCulture, $"Saison {Name(season.StartsOn)}, Woche {week} von {Weeks}.") + (season.Motto.Length > 0 ? " Leitsatz: " + season.Motto : ""),
            .. season.Goals.Select(goal => $"- {ProjectRules.AreaName(goal.Area)}: {goal.Title}"
                + (goal.Target is { } target ? string.Create(CultureInfo.InvariantCulture, $" ({goal.Progress} von {target})") : "")
                + (goal.Routines.Count > 0 ? ". Routinen: " + string.Join("; ", goal.Routines.Select(r => r.Title)) : "")
                + (IfThen(goal.IfText, goal.ThenText) is { Length: > 0 } plan ? ". " + plan : "")),
        ];
    }

    /// <summary>The prompt for routines of one goal: area, goal and obstacle, nothing else. No name, no date.</summary>
    public static string SuggestionPrompt(SeasonGoal goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        return string.Join("\n",
        [
            "SAISON ROUTINEN",
            "Ein Mensch plant eine Saison von zwölf Wochen. Schlage für sein Ziel genau drei Routinen vor: regelmäßige, konkrete Handlungen, die das Ziel tragen und in einen Kalender passen (mit Wochentag oder Häufigkeit, höchstens 8 Wörter, Verb oder Zeitangabe am Anfang).",
            "Dazu einen Dann-Satz für das genannte Hindernis: was er stattdessen tut, kleiner, aber am selben Tag (höchstens 14 Wörter, ohne „Wenn“ und ohne „dann“ am Anfang).",
            $"Ziel ({ProjectRules.AreaName(goal.Area)}): {goal.Title}" + (goal.IfText.Length > 0 ? $" | Hindernis: {goal.IfText}" : ""),
            .. goal.Routines.Count > 0 ? ["Diese Routinen hat er schon, nicht wiederholen:", .. goal.Routines.Select(r => "- " + r.Title)] : Array.Empty<string>(),
            "Antworte nur mit JSON: {\"routines\": [string, string, string], \"then\": string}",
        ]);
    }

    /// <summary>Checks Claude's suggestion: at most three routines of 3 to 80 characters, none that the goal already has, one then-sentence. Null when nothing usable is left.</summary>
    public static RoutineSuggestion? CheckSuggestion(System.Text.Json.Nodes.JsonObject? answer, SeasonGoal goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        var routines = (answer?["routines"] as System.Text.Json.Nodes.JsonArray ?? [])
            .Select(node => node is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) ? ProjectRules.Clean(text, 80) : "")
            .Where(text => text.Length >= 3 && text.IndexOfAny(['<', '>', '{', '}', '[', ']']) < 0 && !goal.Routines.Any(r => string.Equals(r.Title, text, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxRoutines).ToList();
        var then = answer?["then"] is System.Text.Json.Nodes.JsonValue thenValue && thenValue.TryGetValue<string>(out var sentence) ? StripLead(ProjectRules.Clean(sentence, MaxThen), "dann ") : "";
        then = then.IndexOfAny(['<', '>', '{', '}', '[', ']']) < 0 ? then : "";
        return routines.Count == 0 && then.Length == 0 ? null : new RoutineSuggestion(routines, then);
    }

    private static string StripLead(string text, string lead)
    {
        var clean = text.Trim();
        return clean.StartsWith(lead, StringComparison.OrdinalIgnoreCase) ? clean[lead.Length..].Trim() : clean;
    }

    private static string LowerFirst(string text) => char.ToLower(text[0], German) + text[1..];
}
