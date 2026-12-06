using System.Globalization;
using System.Text.RegularExpressions;

namespace Life.Web.Projects;

/// <summary>
/// Fewer things at once: at most three active projects, each with hours per week as its goal.
/// Pure rules without a database, so tests check them directly.
/// </summary>
public static partial class ProjectRules
{
    /// <summary>The limit is hard. A fourth project only by swapping.</summary>
    public const int Limit = 3;
    public const decimal MaxHours = 40;
    public const int MaxName = 60;
    public const int MaxNextStep = 140;

    public static readonly IReadOnlyList<decimal> HourChoices = [1, 2, 4, 6, 8, 10];
    public static readonly IReadOnlyList<int> PercentChoices = [20, 40, 60, 80, 90];

    public static readonly IReadOnlyList<(string Code, string Name)> Areas =
        [("work", "Arbeit"), ("body", "Körper"), ("rest", "Ruhe"), ("people", "Menschen"), ("money", "Geld"), ("time", "Zeit")];

    public static readonly IReadOnlyList<(string Code, string Name)> Statuses =
        [("active", "Aktiv"), ("parked", "Geparkt"), ("handed_over", "Abgegeben"), ("done", "Fertig")];

    public const string LimitMessage = "Drei Projekte sind aktiv. Park oder gib zuerst eines ab.";

    [GeneratedRegex(@"[\u0000-\u001f\u007f]")]
    private static partial Regex Control();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static string Clean(string? input, int max)
    {
        var text = Whitespace().Replace(Control().Replace(input ?? "", " "), " ").Trim();
        return text.Length > max ? text[..max].Trim() : text;
    }

    public static string AreaOrDefault(string? area) => Areas.Any(a => a.Code == area) ? area! : "work";

    public static string AreaName(string code) => Areas.FirstOrDefault(a => a.Code == code).Name ?? code;

    public static string StatusName(string code) => Statuses.FirstOrDefault(s => s.Code == code).Name ?? code;

    /// <summary>Hours per week between a half and forty, rounded to halves. Null when out of range.</summary>
    public static decimal? Hours(decimal? hours) => hours is >= 0.5m and <= MaxHours ? Math.Round(hours.Value * 2, MidpointRounding.AwayFromZero) / 2 : null;

    /// <summary>May a project get this status? Activating only works below the limit.</summary>
    public static string? StatusChangeError(string? to, int otherActive)
    {
        if (!Statuses.Any(s => s.Code == to))
        {
            return "Diesen Status gibt es nicht.";
        }

        return to == "active" && otherActive >= Limit ? LimitMessage : null;
    }

    /// <summary>"3,5 h", "45 Min".</summary>
    public static string Duration(double minutes)
    {
        var whole = Math.Max(0, (int)Math.Round(minutes));
        if (whole < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{whole} Min");
        }

        var hours = Math.Round(whole / 30.0, MidpointRounding.AwayFromZero) / 2;
        return hours.ToString("0.#", CultureInfo.GetCultureInfo("de-DE")) + " h";
    }

    /// <summary>Stopwatch: "1:05:09" or "5:09".</summary>
    public static string Clock(double seconds)
    {
        var total = Math.Max(0, (int)Math.Floor(seconds));
        var (hours, minutes, rest) = (total / 3600, total % 3600 / 60, total % 60);
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{rest:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{rest:00}");
    }

    /// <summary>Stopwatch seconds since the start, without pauses. Keeps running while the app is closed.</summary>
    public static double StopwatchSeconds(DateTimeOffset startedAt, int pauseSeconds, DateTimeOffset? pausedAt, DateTimeOffset now)
        => Math.Max(0, ((pausedAt ?? now) - startedAt).TotalSeconds - pauseSeconds);
}
