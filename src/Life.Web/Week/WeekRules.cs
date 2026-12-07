using Life.Web.Calendar;

namespace Life.Web.Week;

public sealed record WeekDay(DateOnly Day, string Abbreviation, IReadOnlyList<Appointment> AllDay, IReadOnlyList<Slot> Busy, int Free);

/// <summary>One rhythm: a dot per day, counted for the week. An empty day is no gap.</summary>
public sealed record Rhythm(string Area, string Name, string Text, IReadOnlyList<bool> On);

public sealed record RhythmInput(
    IReadOnlyList<DateOnly> Days, IReadOnlyDictionary<DateOnly, int> Done, IReadOnlyCollection<DateOnly> Training, int Strength, int StrengthGoal,
    int Zone2Minutes, IReadOnlyCollection<DateOnly> Rest, IReadOnlyCollection<DateOnly> Contacts, IReadOnlyCollection<DateOnly> Bookings);

/// <summary>The week (Life 2.0): seven days with appointments and free time, rhythms instead of streaks. Pure.</summary>
public static class WeekRules
{
    public static readonly IReadOnlyList<string> Abbreviations = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    public static readonly IReadOnlyList<string> Names = ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"];

    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static IReadOnlyList<DateOnly> Days(DateOnly monday) => [.. Enumerable.Range(0, 7).Select(monday.AddDays)];

    public static IReadOnlyList<WeekDay> Calendar(IReadOnlyList<Appointment> appointments, DateOnly monday)
        => [.. Days(monday).Select((day, i) =>
        {
            var plan = CalendarRules.Plan(appointments, day);
            return new WeekDay(day, Abbreviations[i], plan.AllDay, [.. plan.Slots.Where(s => s.Kind != "free")], plan.Free);
        })];

    public static string Duration(int minutes) => minutes >= 60 ? $"{minutes / 60} h{(minutes % 60 > 0 ? $" {minutes % 60}" : "")}" : $"{minutes} min";

    private static string OnDays(int n) => n == 1 ? "1 Tag" : $"{n} Tagen";

    public static IReadOnlyList<Rhythm> Rhythms(RhythmInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        IReadOnlyList<bool> On(IEnumerable<DateOnly> days)
        {
            var set = days.ToHashSet();
            return [.. input.Days.Select(set.Contains)];
        }

        var doneDays = input.Done.Where(d => d.Value > 0).Select(d => d.Key).ToList();
        var done = input.Done.Values.Sum();
        var rest = input.Rest.Distinct().Count();
        var contacts = input.Contacts.Distinct().Count();
        var bookings = input.Bookings.Distinct().Count();
        return
        [
            new("time", "Erledigt", done > 0 ? $"{done} {(done == 1 ? "Aufgabe" : "Aufgaben")} an {OnDays(doneDays.Count)}" : "Die erste Aufgabe der Woche wartet", On(doneDays)),
            new("body", "Bewegung", $"Kraft {input.Strength} von {input.StrengthGoal}{(input.Zone2Minutes > 0 ? $" · {input.Zone2Minutes} Min. Ausdauer" : "")}", On(input.Training)),
            new("rest", "Ruhe", rest > 0 ? $"an {OnDays(rest)}, Ziel jeden Tag fünf Minuten" : "Fünf Minuten Atem zählen schon", On(input.Rest)),
            new("people", "Menschen", contacts > 0 ? $"Kontakt an {OnDays(contacts)}" : "Eine kurze Nachricht zählt schon", On(input.Contacts)),
            new("money", "Geld", bookings > 0 ? $"Ausgaben an {OnDays(bookings)} festgehalten" : "Ausgaben festhalten, dann stimmen die Töpfe", On(input.Bookings)),
        ];
    }
}
