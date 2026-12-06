using System.Text.RegularExpressions;

namespace Life.Web.People;

/// <summary>People: circles, how often contact would be good, birthdays, friendship hours. Pure rules.</summary>
public static class PeopleRules
{
    public static readonly IReadOnlyList<(string Code, string Name, int Rhythm)> Circles =
        [("family", "Familie", 7), ("friends", "Freunde", 21), ("team", "Team", 14), ("network", "Netzwerk und Kunden", 60)];

    public static readonly IReadOnlyList<(int Days, string Name)> Rhythms =
        [(7, "jede Woche"), (14, "alle 2 Wochen"), (21, "alle 3 Wochen"), (30, "monatlich"), (60, "alle 2 Monate"), (90, "alle 3 Monate")];

    public static readonly IReadOnlyList<(string Code, string Name, int? Minutes)> Contacts =
        [("meet1", "Treffen 1 Std.", 60), ("meet3", "Abend 3 Std.", 180), ("call", "Telefoniert", 20), ("message", "Nachricht", null)];

    /// <summary>The ring goal for hours with people per week, as in 0.40.</summary>
    public const int WeekHours = 6;

    public static string CircleName(string? code) => Circles.FirstOrDefault(c => c.Code == code).Name ?? "";

    /// <summary>Due when the last contact is longer ago than the rhythm. Without contact the day the person was added counts as the start.</summary>
    public static (int Since, bool Due) Due(DateOnly? last, DateOnly added, int rhythm, DateOnly today)
    {
        var since = today.DayNumber - (last ?? added).DayNumber;
        return (since, since >= rhythm);
    }

    /// <summary>Days until the next birthday, 0 is today. A 29 February falls on the 28th in other years.</summary>
    public static int UntilBirthday(DateOnly birthday, DateOnly today)
    {
        DateOnly In(int year) => new(year, birthday.Month, birthday.Month == 2 && birthday.Day == 29 && !DateTime.IsLeapYear(year) ? 28 : birthday.Day);
        var thisYear = In(today.Year).DayNumber - today.DayNumber;
        return thisYear >= 0 ? thisYear : In(today.Year + 1).DayNumber - today.DayNumber;
    }

    /// <summary>Friendship takes time: about 50 hours to a casual friend, 90 to a friend, over 200 to a close friend (Hall 2018).</summary>
    public static (string Stage, int? Next) Friendship(double hours)
        => hours >= 200 ? ("enger Freund", null) : hours >= 90 ? ("Freund", 200) : hours >= 50 ? ("lockerer Freund", 90) : ("Bekannte", 50);

    public static string Since(DateOnly? last, int since)
        => last is null ? "noch kein Kontakt" : since switch { 0 => "heute", 1 => "gestern", _ => $"vor {since} Tagen" };

    /// <summary>The known people a text names, as whole words, a genitive s allowed. Runs in Life, without Claude.</summary>
    public static IReadOnlyList<T> Mentioned<T>(string text, IEnumerable<T> people, Func<T, string> name)
        => [.. people.Where(p => Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name(p))}s?(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))];
}
