using System.Globalization;

namespace Life.Web.Security;

/// <summary>Date and day boundaries in Berlin, in one place. Never fixed offsets like +01:00.</summary>
public sealed class BerlinClock(TimeProvider clock)
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Berlin).DateTime);

    /// <summary>Midnight in Berlin for today as a real instant. Correct on the days the clocks change.</summary>
    public DateTimeOffset DayStart
    {
        get
        {
            var midnight = Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            return new DateTimeOffset(midnight, Berlin.GetUtcOffset(midnight));
        }
    }

    /// <summary>For the page title, e.g. "Freitag, 4. Dezember".</summary>
    public string TodayLine => Today.ToString("dddd, d. MMMM", German);
}
