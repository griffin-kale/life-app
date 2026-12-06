using System.Text.RegularExpressions;

namespace Life.Web.Calendar;

public sealed record Appointment(DateTimeOffset Start, DateTimeOffset End, bool AllDay, string Title, string Kind);

public sealed record Slot(int From, int To, string Title, string Kind);

public sealed record DayPlan(IReadOnlyList<Appointment> AllDay, IReadOnlyList<Slot> Slots, int Free);

/// <summary>
/// The calendar as a picture of the day: appointments, free gaps, and what Claude may learn of them. Times in Berlin. Pure.
/// </summary>
public static partial class CalendarRules
{
    public static readonly IReadOnlyList<(string Code, string Name)> Kinds = [("private", "Privat"), ("family", "Familie"), ("work", "Arbeit")];

    public const int DayFrom = 8 * 60;
    public const int DayTo = 19 * 60;

    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly string[] Weekdays = ["Sonntag", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag"];

    [GeneratedRegex("famil|kinder|gemeinsam|zuhause", RegexOptions.IgnoreCase)]
    private static partial Regex FamilyName();

    [GeneratedRegex(@"arbeit|work|büro|buero|job", RegexOptions.IgnoreCase)]
    private static partial Regex WorkName();

    [GeneratedRegex(@"^(p\d{1,3}-)?caldav\.icloud\.com$")]
    private static partial Regex ICloudHost();

    /// <summary>Words that make an appointment go to Claude only as "Termin privat" (Peter, 26.10.2026).</summary>
    [GeneratedRegex(@"(arzt|ärzt|praxis|therap|psych|klinik|krankenhaus|zahn|physio|ortho|gyn|\burolog|derma|\blabor|blutabnahme|impf|untersuch|\bop\b|\breha\b|beratung|coaching|anwalt|anwält|gericht|notar|polizei|bank|kredit|schuld|amt\b|jobcenter|bewerbung|vorstellungsgespräch|beerdigung|trauer)", RegexOptions.IgnoreCase)]
    private static partial Regex Sensitive();

    [GeneratedRegex(@"\b(mit|bei|von|für)\s+((?:(?:Frau|Herrn?|Dr\.?)\s+)?[A-ZÄÖÜ][\p{L}-]+(?:\s+[A-ZÄÖÜ][\p{L}-]+)?)")]
    private static partial Regex Someone();

    public static string KindName(string? code) => Kinds.FirstOrDefault(k => k.Code == code).Name ?? "Privat";

    /// <summary>A calendar whose name sounds like family is family on the first sync, one like work is work.</summary>
    public static string GuessKind(string name) => FamilyName().IsMatch(name) ? "family" : WorkName().IsMatch(name) ? "work" : "private";

    /// <summary>Only iCloud over https on port 443. Every address from iCloud passes this before Life connects.</summary>
    public static bool HostAllowed(string? address)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Port == 443
            && string.IsNullOrEmpty(uri.UserInfo) && ICloudHost().IsMatch(uri.Host);

    public static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// <summary>Minutes since midnight on this Berlin day. Before the day 0, after it 1440.</summary>
    public static int MinutesOn(DateTimeOffset instant, DateOnly day)
    {
        var local = TimeZoneInfo.ConvertTime(instant, Berlin);
        var date = DateOnly.FromDateTime(local.DateTime);
        return date < day ? 0 : date > day ? 1440 : local.Hour * 60 + local.Minute;
    }

    /// <summary>Appointments that touch this day. All-day ones count by their dates, the end date not included.</summary>
    public static IReadOnlyList<Appointment> On(IEnumerable<Appointment> appointments, DateOnly day)
        => [.. appointments.Where(a => a.AllDay
            ? DateOnly.FromDateTime(a.Start.UtcDateTime) <= day && (day < DateOnly.FromDateTime(a.End.UtcDateTime) || DateOnly.FromDateTime(a.Start.UtcDateTime) == day)
            : MinutesOn(a.Start, day) < 1440 && MinutesOn(a.End, day) > 0)];

    /// <summary>The day between 8 and 19 o'clock: appointments and gaps of at least 30 minutes.</summary>
    public static DayPlan Plan(IEnumerable<Appointment> appointments, DateOnly day, int from = DayFrom, int to = DayTo)
    {
        var today = On(appointments, day);
        var fixedSlots = today.Where(a => !a.AllDay).Select(a => new Slot(MinutesOn(a.Start, day), MinutesOn(a.End, day), a.Title, a.Kind))
            .Where(s => s.To > s.From).OrderBy(s => s.From).ThenBy(s => s.To).ToList();
        var slots = new List<Slot>();
        var pointer = from;
        var free = 0;
        void Gap(int a, int b)
        {
            if (b - a >= 30)
            {
                slots.Add(new Slot(a, b, "", "free"));
                free += b - a;
            }
        }

        foreach (var slot in fixedSlots)
        {
            if (slot.From > pointer && pointer < to)
            {
                Gap(pointer, Math.Min(slot.From, to));
            }

            slots.Add(slot);
            pointer = Math.Max(pointer, slot.To);
        }

        if (pointer < to)
        {
            Gap(pointer, to);
        }

        return new DayPlan([.. today.Where(a => a.AllDay)], slots, free);
    }

    /// <summary>Free minutes between 8 and 19 o'clock, overlapping appointments counted once.</summary>
    public static int FreeMinutes(IEnumerable<Slot> slots, int from = DayFrom, int to = DayTo)
    {
        var taken = 0;
        var end = from;
        foreach (var slot in slots.Where(s => s.Kind != "free").OrderBy(s => s.From))
        {
            var a = Math.Max(slot.From, end);
            var b = Math.Min(slot.To, to);
            if (b > a)
            {
                taken += b - a;
                end = b;
            }
        }

        return Math.Max(0, to - from - taken);
    }

    /// <summary>
    /// A title as Claude may see it: sensitive ones as "Termin privat", unknown names after mit, bei, von, für as "jemandem".
    /// Known names are masked by the pseudonymizer anyway.
    /// </summary>
    public static string SafeTitle(string raw, IReadOnlyCollection<string> known)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(known);
        var title = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        title = title.Length > 60 ? title[..60] : title;
        if (title.Length == 0 || Sensitive().IsMatch(title))
        {
            return "Termin privat";
        }

        return Someone().Replace(title, match =>
        {
            var core = Regex.Replace(match.Groups[2].Value, @"^(Frau|Herrn?|Dr\.?)\s+", "");
            var first = core.Split(' ')[0];
            return known.Any(k => k.Equals(core, StringComparison.OrdinalIgnoreCase) || k.Split(' ').Contains(first, StringComparer.OrdinalIgnoreCase))
                ? match.Value
                : $"{match.Groups[1].Value} jemandem";
        });
    }

    /// <summary>What the coach learns of the calendar: today without a date, family only as "Familie", then planned hours per weekday.</summary>
    public static IReadOnlyList<string> CoachLines(IReadOnlyList<Appointment> appointments, DateOnly today, int nowMinutes, IReadOnlyCollection<string> known)
    {
        ArgumentNullException.ThrowIfNull(appointments);
        if (appointments.Count == 0)
        {
            return ["Kalender: heute keine Termine eingetragen."];
        }

        string Title(string title, string kind) => kind == "family" ? "Familie (geschützt, nichts hineinplanen)" : SafeTitle(title, known) + (kind == "work" ? " (Arbeit)" : "");
        var plan = Plan(appointments, today);
        var lines = new List<string>();
        var busy = plan.Slots.Where(s => s.Kind != "free").ToList();
        lines.Add(busy.Count > 0 || plan.AllDay.Count > 0
            ? "Termine heute:\n" + string.Join('\n', plan.AllDay.Select(a => $"- ganztägig: {Title(a.Title, a.Kind)}").Concat(busy.Select(s => $"- {Clock(s.From)}–{Clock(s.To)} {Title(s.Title, s.Kind)}")))
            : "Termine heute: keine.");
        var free = plan.Slots.Where(s => s.Kind == "free" && s.To > nowMinutes).ToList();
        lines.Add(free.Count > 0
            ? "Freie Zeit heute (zwischen 8 und 19 Uhr): " + string.Join(", ", free.Select(s => $"{Clock(Math.Max(s.From, nowMinutes))}–{Clock(s.To)}"))
            : "Heute keine freie Zeit mehr zwischen 8 und 19 Uhr.");
        var load = Enumerable.Range(1, 6).Select(i =>
        {
            var day = today.AddDays(i);
            var p = Plan(appointments, day);
            var planned = p.Slots.Where(s => s.Kind != "free").Sum(s => s.To - s.From);
            var family = p.Slots.Any(s => s.Kind == "family") || p.AllDay.Any(a => a.Kind == "family");
            return $"{Weekdays[(int)day.DayOfWeek]} {(Math.Round(planned / 30.0) / 2).ToString(System.Globalization.CultureInfo.InvariantCulture)} Std.{(family ? " (mit Familie)" : "")}";
        });
        lines.Add("Verplant in den nächsten Tagen (8 bis 19 Uhr): " + string.Join(", ", load));
        return lines;
    }
}
