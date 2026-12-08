using System.Globalization;

namespace Life.Web.Security;

/// <summary>Date and day boundaries in Berlin, in one place. Never fixed offsets like +01:00.</summary>
public sealed class BerlinClock(TimeProvider clock)
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public DateTimeOffset UtcNow => clock.GetUtcNow();

    /// <summary>The Berlin clock time of a moment, like "14:05".</summary>
    public static string TimeOfDay(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Berlin).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Berlin).DateTime);

    /// <summary>Minutes since midnight in Berlin.</summary>
    public int MinuteOfDay => (int)TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Berlin).TimeOfDay.TotalMinutes;

    /// <summary>Midnight in Berlin for today as a real instant. Correct on the days the clocks change.</summary>
    public DateTimeOffset DayStart
    {
        get
        {
            var midnight = Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            return new DateTimeOffset(midnight, Berlin.GetUtcOffset(midnight));
        }
    }

    /// <summary>Monday midnight in Berlin of the running week, as a real instant.</summary>
    public DateTimeOffset WeekStart
    {
        get
        {
            var monday = Today.AddDays(-(((int)Today.DayOfWeek + 6) % 7)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            return new DateTimeOffset(monday, Berlin.GetUtcOffset(monday));
        }
    }

    /// <summary>A deadline relative to today, so no date goes to Claude: "heute", "morgen", "in 3 Tagen", "2 Tage überfällig".</summary>
    public string Relative(DateOnly? due)
    {
        if (due is not { } date)
        {
            return "-";
        }

        var days = date.DayNumber - Today.DayNumber;
        return days switch
        {
            0 => "heute",
            1 => "morgen",
            > 1 => string.Create(CultureInfo.InvariantCulture, $"in {days} Tagen"),
            -1 => "gestern überfällig",
            _ => string.Create(CultureInfo.InvariantCulture, $"{-days} Tage überfällig"),
        };
    }

    /// <summary>The weekday in German, e.g. "Sonntag". The only thing about the date that goes into a prompt.</summary>
    public string Weekday => Today.ToString("dddd", German);

    /// <summary>For the page title, e.g. "Freitag, 4. Dezember".</summary>
    public string TodayLine => Today.ToString("dddd, d. MMMM", German);
}
