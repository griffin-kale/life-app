using Dapper;
using Life.Web.Body;
using Life.Web.Calendar;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Week;

public sealed record WeekView(DateOnly Monday, DateOnly Today, bool HasCalendar, IReadOnlyList<WeekDay> Days, IReadOnlyList<Rhythm> Rhythms);

/// <summary>The week from Monday to Sunday: appointments per day with free time, plus the rhythms of the five areas.</summary>
public sealed class WeekRepository(Database database, CalendarRepository calendar, BodyRepository body, BerlinClock clock)
{
    public async Task<WeekView> WeekAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        var monday = WeekRules.Monday(today);
        var days = WeekRules.Days(monday);
        var status = await calendar.StatusAsync(userId, cancellationToken).ConfigureAwait(false);
        var hasCalendar = status.Available && status.Calendars.Any(c => c.Shown);
        var appointments = hasCalendar ? await calendar.AppointmentsAsync(userId, monday, 7, cancellationToken).ConfigureAwait(false) : [];
        var training = await body.WeekAsync(userId, cancellationToken).ConfigureAwait(false);
        var range = new { UserId = userId, From = monday.ToDateTime(TimeOnly.MinValue), To = monday.AddDays(7).ToDateTime(TimeOnly.MinValue), FromInstant = CalendarRepository.DayStart(monday), ToInstant = CalendarRepository.DayStart(monday.AddDays(7)) };
        var (done, moved, zone2, rest, contacts, bookings) = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            CommandDefinition Query(string sql) => new(sql, range, transaction, cancellationToken: cancellationToken);
            async Task<List<DateOnly>> Dates(string sql) => [.. (await connection.QueryAsync<DateTime>(Query(sql)).ConfigureAwait(false)).Select(DateOnly.FromDateTime)];
            var doneRows = (await connection.QueryAsync<(DateTime Day, int Count)>(Query(
                "select (done_at at time zone 'Europe/Berlin')::date, count(*)::int from items where user_id = @UserId and status = 'done' and done_at >= @FromInstant and done_at < @ToInstant group by 1")).ConfigureAwait(false))
                .ToDictionary(r => DateOnly.FromDateTime(r.Day), r => r.Count);
            var movedDays = await Dates("select distinct day from workouts where user_id = @UserId and day >= @From and day < @To").ConfigureAwait(false);
            var zone2Minutes = await connection.ExecuteScalarAsync<int>(Query("select coalesce(sum(zone2_minutes), 0)::int from workouts where user_id = @UserId and day >= @From and day < @To")).ConfigureAwait(false);
            var restDays = await Dates("select day from rest_sessions where user_id = @UserId and day >= @From and day < @To group by day having sum(seconds) >= 60").ConfigureAwait(false);
            var contactDays = await Dates("select distinct day from contacts where user_id = @UserId and day >= @From and day < @To").ConfigureAwait(false);
            var bookingDays = await Dates("select distinct day from money_bookings where user_id = @UserId and day >= @From and day < @To").ConfigureAwait(false);
            return (doneRows, movedDays, zone2Minutes, restDays, contactDays, bookingDays);
        }, cancellationToken).ConfigureAwait(false);
        var rhythms = WeekRules.Rhythms(new RhythmInput(days, done, moved, training.Strength, training.StrengthGoal, zone2, rest, contacts, bookings));
        return new WeekView(monday, today, hasCalendar, hasCalendar ? WeekRules.Calendar(appointments, monday) : [], rhythms);
    }
}
