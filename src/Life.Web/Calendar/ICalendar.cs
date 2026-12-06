using System.Globalization;
using System.Text;

namespace Life.Web.Calendar;

/// <summary>One occurrence of an event. All-day ones start and end at midnight UTC of their dates, the end day not included.</summary>
public sealed record Occurrence(string Uid, DateTimeOffset Start, DateTimeOffset End, bool AllDay, string Title);

/// <summary>
/// Reads iCalendar (RFC 5545) without a package: unfolding, escapes, time zones by IANA name, repeating events
/// (DAILY, WEEKLY, MONTHLY, YEARLY with INTERVAL, COUNT, UNTIL, BYDAY, BYMONTHDAY), EXDATE, moved single dates
/// (RECURRENCE-ID) and cancelled ones. What iCloud sends is foreign input: sizes and loops are capped. Pure, without network.
/// </summary>
public static class ICalendar
{
    private const int MaxSteps = 20000;
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly string[] Days = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    private sealed record Property(string Name, Dictionary<string, string> Parameters, string Value);

    private sealed class Event
    {
        public string Uid { get; set; } = "";

        public string Title { get; set; } = "";

        public string Status { get; set; } = "";

        public Property? Start { get; set; }

        public Property? End { get; set; }

        public string? Duration { get; set; }

        public string? Rule { get; set; }

        public List<Property> Excluded { get; } = [];

        public Property? RecurrenceId { get; set; }
    }

    public static IReadOnlyList<Occurrence> Parse(string ics, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(ics);
        var events = Events(ics);
        var result = new List<Occurrence>();
        foreach (var group in events.Where(e => e.Start is not null).GroupBy(e => e.Uid, StringComparer.Ordinal))
        {
            var master = group.FirstOrDefault(e => e.RecurrenceId is null) ?? group.First();
            var moved = group.Where(e => e.RecurrenceId is not null).ToList();
            var movedKeys = moved.Select(e => Moment(e.RecurrenceId!).Instant).ToHashSet();
            if (master.RecurrenceId is null)
            {
                foreach (var occurrence in Expand(master, from, to))
                {
                    if (!movedKeys.Contains(occurrence.Start) && master.Status != "CANCELLED")
                    {
                        result.Add(occurrence);
                    }
                }
            }

            foreach (var single in moved.Where(e => e.Status != "CANCELLED"))
            {
                var (start, allDay, zone) = Moment(single.Start!);
                var end = EndOf(single, start, allDay, zone);
                if (end > from && start < to)
                {
                    result.Add(new Occurrence(master.Uid, start, end, allDay, single.Title.Length > 0 ? single.Title : master.Title));
                }
            }

            if (result.Count > 2000)
            {
                break;
            }
        }

        return result;
    }

    private static List<Event> Events(string ics)
    {
        var events = new List<Event>();
        Event? current = null;
        var depth = 0;
        foreach (var property in Lines(ics))
        {
            if (property.Name == "BEGIN")
            {
                if (property.Value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase) && current is null)
                {
                    current = new Event();
                    depth = 0;
                }
                else if (current is not null)
                {
                    depth++;
                }

                continue;
            }

            if (property.Name == "END" && current is not null)
            {
                if (depth > 0)
                {
                    depth--;
                }
                else
                {
                    events.Add(current);
                    current = null;
                }

                continue;
            }

            if (current is null || depth > 0)
            {
                continue;
            }

            switch (property.Name)
            {
                case "UID": current.Uid = Clip(property.Value, 200); break;
                case "SUMMARY": current.Title = Clip(Unescape(property.Value), 200); break;
                case "STATUS": current.Status = property.Value.Trim().ToUpperInvariant(); break;
                case "DTSTART": current.Start = property; break;
                case "DTEND": current.End = property; break;
                case "DURATION": current.Duration = property.Value; break;
                case "RRULE": current.Rule = property.Value; break;
                case "EXDATE": current.Excluded.Add(property); break;
                case "RECURRENCE-ID": current.RecurrenceId = property; break;
                default: break;
            }
        }

        return events;
    }

    private static IEnumerable<Property> Lines(string ics)
    {
        var unfolded = new StringBuilder();
        foreach (var raw in ics.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t'))
            {
                unfolded.Append(raw.AsSpan(1));
                continue;
            }

            if (unfolded.Length > 0)
            {
                yield return Split(unfolded.ToString());
            }

            unfolded.Clear().Append(raw.TrimEnd('\r'));
        }

        if (unfolded.Length > 0)
        {
            yield return Split(unfolded.ToString());
        }
    }

    private static Property Split(string line)
    {
        // The value starts at the first colon outside quotes.
        var quoted = false;
        var colon = -1;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
            }
            else if (line[i] == ':' && !quoted)
            {
                colon = i;
                break;
            }
        }

        if (colon < 0)
        {
            return new Property("", [], "");
        }

        var head = line[..colon].Split(';');
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in head.Skip(1))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                parameters[part[..equals]] = part[(equals + 1)..].Trim('"');
            }
        }

        return new Property(head[0].ToUpperInvariant(), parameters, line[(colon + 1)..]);
    }

    private static string Unescape(string value)
        => value.Replace("\\n", " ", StringComparison.OrdinalIgnoreCase).Replace("\\,", ",", StringComparison.Ordinal).Replace("\\;", ";", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);

    private static string Clip(string value, int max)
    {
        var clean = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length > max ? clean[..max] : clean;
    }

    private static TimeZoneInfo Zone(Property property)
    {
        if (property.Parameters.TryGetValue("TZID", out var id))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                return Berlin;
            }
        }

        return Berlin;
    }

    /// <summary>The instant, whether it is a date, and the zone its local times live in (UTC for Z times).</summary>
    private static (DateTimeOffset Instant, bool AllDay, TimeZoneInfo Zone) Moment(Property property)
        => Moment(property.Value.Split(',')[0].Trim(), property, Zone(property));

    private static (DateTimeOffset Instant, bool AllDay, TimeZoneInfo Zone) Moment(string value, Property property, TimeZoneInfo zone)
    {
        if (value.Length == 8 || property.Parameters.TryGetValue("VALUE", out var kind) && kind.Equals("DATE", StringComparison.OrdinalIgnoreCase))
        {
            var day = DateTime.ParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture);
            return (new DateTimeOffset(day, TimeSpan.Zero), true, TimeZoneInfo.Utc);
        }

        if (value.EndsWith('Z'))
        {
            var utc = DateTime.ParseExact(value[..15], "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
            return (new DateTimeOffset(utc, TimeSpan.Zero), false, TimeZoneInfo.Utc);
        }

        var local = DateTime.ParseExact(value[..15], "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        return (Local(local, zone), false, zone);
    }

    private static DateTimeOffset Local(DateTime local, TimeZoneInfo zone)
    {
        // A time that does not exist (the hour skipped in spring) moves on by the gap.
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static DateTimeOffset EndOf(Event e, DateTimeOffset start, bool allDay, TimeZoneInfo zone)
    {
        if (e.End is not null)
        {
            var end = Moment(e.End).Instant;
            return end > start ? end : start;
        }

        if (e.Duration is { } duration && ParseDuration(duration) is { } span)
        {
            return allDay ? start.Add(span) : Local(TimeZoneInfo.ConvertTime(start, zone).DateTime.Add(span), zone);
        }

        return allDay ? start.AddDays(1) : start;
    }

    /// <summary>PT1H30M, P1D, P1W and so on.</summary>
    private static TimeSpan? ParseDuration(string text)
    {
        var value = text.Trim().TrimStart('+');
        if (!value.StartsWith('P'))
        {
            return null;
        }

        var span = TimeSpan.Zero;
        var number = new StringBuilder();
        var timePart = false;
        foreach (var c in value[1..])
        {
            if (char.IsAsciiDigit(c))
            {
                number.Append(c);
                continue;
            }

            if (c == 'T')
            {
                timePart = true;
                continue;
            }

            if (number.Length == 0 || number.Length > 6)
            {
                return null;
            }

            var n = int.Parse(number.ToString(), CultureInfo.InvariantCulture);
            span += c switch
            {
                'W' => TimeSpan.FromDays(7 * n),
                'D' => TimeSpan.FromDays(n),
                'H' when timePart => TimeSpan.FromHours(n),
                'M' when timePart => TimeSpan.FromMinutes(n),
                'S' when timePart => TimeSpan.FromSeconds(n),
                _ => TimeSpan.Zero,
            };
            number.Clear();
        }

        return span;
    }

    private static IEnumerable<Occurrence> Expand(Event e, DateTimeOffset from, DateTimeOffset to)
    {
        var (start, allDay, zone) = Moment(e.Start!);
        var end = EndOf(e, start, allDay, zone);
        var length = TimeZoneInfo.ConvertTime(end, zone).DateTime - TimeZoneInfo.ConvertTime(start, zone).DateTime;
        if (e.Rule is null)
        {
            if (end > from && start < to || end == start && start >= from && start < to)
            {
                yield return new Occurrence(e.Uid, start, end, allDay, e.Title);
            }

            yield break;
        }

        var excluded = e.Excluded.SelectMany(x => x.Value.Split(',').Select(v => Moment(v.Trim(), x, Zone(x)).Instant)).ToHashSet();
        var localStart = TimeZoneInfo.ConvertTime(start, zone).DateTime;
        foreach (var local in Starts(e.Rule, localStart, zone, to))
        {
            var instant = allDay ? new DateTimeOffset(local.Date, TimeSpan.Zero) : Local(local, zone);
            var finish = allDay ? instant.Add(length) : Local(local.Add(length), zone);
            if (excluded.Contains(instant) || instant >= to || finish <= from && !(finish == instant && instant >= from))
            {
                continue;
            }

            yield return new Occurrence(e.Uid, instant, finish, allDay, e.Title);
        }
    }

    /// <summary>The local starts a rule produces, in order, up to the end of the window.</summary>
    private static IEnumerable<DateTime> Starts(string rule, DateTime first, TimeZoneInfo zone, DateTimeOffset to)
    {
        var parts = rule.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].ToUpperInvariant(), p => p[1].ToUpperInvariant(), StringComparer.Ordinal);
        var frequency = parts.GetValueOrDefault("FREQ", "");
        var interval = int.TryParse(parts.GetValueOrDefault("INTERVAL", "1"), NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i is > 0 and < 1000 ? i : 1;
        int? count = int.TryParse(parts.GetValueOrDefault("COUNT", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var c) && c > 0 ? Math.Min(c, MaxSteps) : null;
        DateTimeOffset? until = parts.TryGetValue("UNTIL", out var u) ? Moment(u, new Property("UNTIL", [], u), zone).Instant : null;
        var byDay = parts.TryGetValue("BYDAY", out var days) ? days.Split(',').Select(ParseDay).Where(d => d.Day >= 0).ToList() : [];
        var byMonthDay = parts.TryGetValue("BYMONTHDAY", out var monthDays)
            ? monthDays.Split(',').Select(d => int.TryParse(d, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0).Where(n => n is >= -31 and <= 31 and not 0).ToList()
            : [];
        var produced = 0;
        var steps = 0;
        var limit = to.UtcDateTime.AddDays(2);

        IEnumerable<DateTime> Period(int n) => frequency switch
        {
            "DAILY" => [first.AddDays((long)n * interval)],
            "WEEKLY" => Weekly(n),
            "MONTHLY" => Monthly(first.AddMonths(n * interval)),
            "YEARLY" => Yearly(n),
            _ => n == 0 ? [first] : [],
        };

        IEnumerable<DateTime> Weekly(int n)
        {
            var monday = first.Date.AddDays(-(((int)first.DayOfWeek + 6) % 7)).AddDays(7L * n * interval);
            var wanted = byDay.Count > 0 ? byDay.Select(d => d.Day) : [(int)first.DayOfWeek];
            return wanted.Select(d => monday.AddDays((d + 6) % 7).Add(first.TimeOfDay)).Order();
        }

        IEnumerable<DateTime> Monthly(DateTime month)
        {
            var start = new DateTime(month.Year, month.Month, 1).Add(first.TimeOfDay);
            var length = DateTime.DaysInMonth(month.Year, month.Month);
            if (byMonthDay.Count > 0)
            {
                return byMonthDay.Select(d => d > 0 ? d : length + d + 1).Where(d => d >= 1 && d <= length).Select(d => start.AddDays(d - 1)).Order();
            }

            if (byDay.Count > 0)
            {
                return byDay.SelectMany(d => NthInMonth(start, length, d.Day, d.Nth)).Order();
            }

            return first.Day <= length ? [start.AddDays(first.Day - 1)] : [];
        }

        IEnumerable<DateTime> Yearly(int n)
        {
            var year = first.Year + n * interval;
            if (first.Month == 2 && first.Day == 29 && !DateTime.IsLeapYear(year))
            {
                return [];
            }

            return [new DateTime(year, first.Month, first.Day).Add(first.TimeOfDay)];
        }

        for (var n = 0; steps < MaxSteps; n++)
        {
            var any = false;
            foreach (var candidate in Period(n))
            {
                any = true;
                steps++;
                if (candidate < first)
                {
                    continue;
                }

                if (until is { } last && Local(candidate, zone) > last || candidate > limit)
                {
                    yield break;
                }

                if (count is { } total && produced >= total)
                {
                    yield break;
                }

                produced++;
                yield return candidate;
            }

            if (!any && frequency is not ("MONTHLY" or "YEARLY"))
            {
                yield break;
            }

            if (frequency is "MONTHLY" or "YEARLY" && first.AddMonths(n * interval * (frequency == "YEARLY" ? 12 : 1)) > limit)
            {
                yield break;
            }

            steps++;
        }
    }

    private static List<DateTime> NthInMonth(DateTime monthStart, int length, int day, int nth)
    {
        var matches = Enumerable.Range(0, length).Select(d => monthStart.AddDays(d)).Where(d => (int)d.DayOfWeek == day).ToList();
        if (nth == 0)
        {
            return matches;
        }

        var index = nth > 0 ? nth - 1 : matches.Count + nth;
        return index >= 0 && index < matches.Count ? [matches[index]] : [];
    }

    private static (int Day, int Nth) ParseDay(string text)
    {
        var code = text.Length >= 2 ? text[^2..] : "";
        var nth = text.Length > 2 && int.TryParse(text[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;
        return (Array.IndexOf(Days, code), nth);
    }
}
