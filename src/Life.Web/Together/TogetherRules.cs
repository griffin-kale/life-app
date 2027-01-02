using System.Globalization;
using Life.Web.Calendar;
using Life.Web.Security;

namespace Life.Web.Together;

/// <summary>One line of a card: when and what. The time is empty for something that lasts the whole day.</summary>
public sealed record TogetherLine(string When, string Title);

/// <summary>Everything the page "Wir" shows. A card without a source is null, one that does not answer says so.</summary>
public sealed record TogetherView(bool Tomorrow, WeatherLook? Weather, bool WeatherMissing, IReadOnlyList<TogetherLine>? Day, bool CalendarMissing, IReadOnlyList<TogetherLine> Soon);

/// <summary>Which appointments stand on "Wir". Pure rules, without network.</summary>
public static class TogetherRules
{
    /// <summary>From this hour on the page shows tomorrow: today is done, the clothes for the morning are laid out.</summary>
    public const int EveningTurns = 18;

    /// <summary>How far ahead "Demnächst" looks, and how many lines it has.</summary>
    public const int SoonDays = 14;
    public const int SoonLines = 2;

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static DateOnly ShownDay(DateTimeOffset now) => BerlinTime.Hour(now) >= EveningTurns ? BerlinTime.Day(now).AddDays(1) : BerlinTime.Day(now);

    /// <summary>The appointments of the shown day that are not over yet, whole days first.</summary>
    public static IReadOnlyList<TogetherLine> Day(IReadOnlyList<Occurrence> all, DateOnly day, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(all);
        return [.. all.Where(o => Touches(o, day) && (o.AllDay || o.End > now || o.Start >= now))
            .OrderByDescending(o => o.AllDay).ThenBy(o => o.Start).ThenBy(o => o.Title, StringComparer.Ordinal)
            .Select(o => new TogetherLine(o.AllDay ? "" : FirstDay(o) < day ? "bis " + BerlinClock.TimeOfDay(o.End) : BerlinClock.TimeOfDay(o.Start), Name(o)))];
    }

    /// <summary>The next single dates after the shown day. What comes back within the window is routine and stays out.</summary>
    public static IReadOnlyList<TogetherLine> Soon(IReadOnlyList<Occurrence> all, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(all);
        var routine = all.GroupBy(o => o.Uid, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return [.. all.Where(o => !routine.Contains(o.Uid) && FirstDay(o) > day && FirstDay(o) <= day.AddDays(SoonDays))
            .OrderBy(FirstDay).ThenByDescending(o => o.AllDay).ThenBy(o => o.Start).Take(SoonLines)
            .Select(o => new TogetherLine(FirstDay(o).ToString("ddd d.M.", German), Name(o)))];
    }

    /// <summary>The morning notification: temperature, clothes, weather and the first appointments.</summary>
    public static string? Morning(TogetherView? view)
    {
        if (view is null)
        {
            return null;
        }

        var parts = new List<string>();
        if (view.Weather is { } weather)
        {
            parts.Add($"{weather.Temperature}, {weather.Note}. {weather.Wear}.");
        }

        if (view.Day is { Count: > 0 } lines)
        {
            parts.Add(string.Join(", ", lines.Take(3).Select(l => l.When.Length > 0 ? l.When + " " + l.Title : l.Title)) + (lines.Count > 3 ? $" und {lines.Count - 3} weitere." : "."));
        }

        return parts.Count > 0 ? string.Join(' ', parts) : null;
    }

    private static string Name(Occurrence o) => o.Title.Length > 0 ? o.Title : "Termin";

    // Whole days carry their date as midnight UTC.
    private static DateOnly FirstDay(Occurrence o) => o.AllDay ? DateOnly.FromDateTime(o.Start.UtcDateTime) : BerlinTime.Day(o.Start);

    private static bool Touches(Occurrence o, DateOnly day)
    {
        if (o.AllDay)
        {
            return FirstDay(o) == day || (FirstDay(o) < day && DateOnly.FromDateTime(o.End.UtcDateTime) > day);
        }

        var opens = BerlinTime.At(day, 0);
        return o.Start < BerlinTime.At(day.AddDays(1), 0) && (o.End > opens || o.Start >= opens);
    }
}
