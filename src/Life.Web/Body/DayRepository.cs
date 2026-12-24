using Dapper;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Body;

/// <summary>What the lens "Bewegen" offers today.</summary>
public sealed record MovePlan(string Code, string Name, int Minutes);

/// <summary>Movement, rest and sleep of one day, each with its seven days from Monday to Sunday.</summary>
public sealed record DailyView(MovePlan Move, bool Moved, IReadOnlyList<bool> MoveDays, bool Rested, IReadOnlyList<bool> RestDays, int? SleepMinutes, IReadOnlyList<bool> SleepDays);

/// <summary>
/// The daily part of Heute (Peter, 24.12.2026): three times strength and once intervals a week, walking on the other days,
/// ten minutes of rest in the evening, seven hours of sleep. Pure, without a database.
/// </summary>
public static class DailyRules
{
    public const int SleepGoalMinutes = 7 * 60;
    public const int RestMinutes = 10;

    /// <summary>From this hour rest stands in front.</summary>
    public const int EveningAt = 18 * 60;

    public static readonly MovePlan Strength = new("strength", "Kraft", 40);
    public static readonly MovePlan Intervals = new("intervals", "Intervalle", 40);
    public static readonly MovePlan Walk = new("walk", "Gehen", 30);

    /// <summary>Strength on a training day until the week's goal is met, intervals once at the weekend, else a walk. A missed day is not made up for.</summary>
    public static MovePlan Plan(DateOnly today, int sessionsPerWeek, int strengthDays, int intervals)
        => strengthDays < sessionsPerWeek && TrainingRules.IsTrainingDay(sessionsPerWeek, today) ? Strength
            : intervals == 0 && (today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) ? Intervals
            : Walk;

    /// <summary>Seven marks from Monday on for the days in the list.</summary>
    public static IReadOnlyList<bool> Marks(DateOnly monday, IEnumerable<DateOnly> days)
    {
        var known = days.ToHashSet();
        return [.. Enumerable.Range(0, 7).Select(i => known.Contains(monday.AddDays(i)))];
    }

    /// <summary>"7:10".</summary>
    public static string Clock(int minutes) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{minutes / 60}:{minutes % 60:00}");
}

/// <summary>Reads the day for Heute and keeps a night entered by hand. Nothing of it goes to Claude.</summary>
public sealed class DayRepository(Database database, BodyRepository body, BerlinClock clock)
{
    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    public async Task<DailyView> TodayAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var sessions = (await body.PlanAsync(userId, cancellationToken).ConfigureAwait(false)).SessionsPerWeek;
        var range = new { UserId = userId, From = Date(monday), To = Date(today) };
        return await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            CommandDefinition Query(string sql) => new(sql, range, transaction, cancellationToken: cancellationToken);
            var workouts = (await connection.QueryAsync<(string Kind, DateTime Day)>(Query("select kind, day from workouts where user_id = @UserId and day between @From and @To")).ConfigureAwait(false)).ToList();
            var rest = (await connection.QueryAsync<DateTime>(Query("select distinct day from rest_sessions where user_id = @UserId and day between @From and @To")).ConfigureAwait(false)).Select(DateOnly.FromDateTime).ToList();
            var nights = (await connection.QueryAsync<(DateTime Day, int Minutes)>(Query("select day, sleep_minutes from body_days where user_id = @UserId and day between @From and @To and sleep_minutes is not null")).ConfigureAwait(false)).ToList();
            var moved = workouts.Select(w => DateOnly.FromDateTime(w.Day)).ToHashSet();
            return new DailyView(
                DailyRules.Plan(today, sessions, workouts.Where(w => w.Kind == "strength").Select(w => w.Day).Distinct().Count(), workouts.Count(w => w.Kind == "intervals")),
                moved.Contains(today), DailyRules.Marks(monday, moved),
                rest.Contains(today), DailyRules.Marks(monday, rest),
                nights.Where(n => DateOnly.FromDateTime(n.Day) == today).Select(n => (int?)n.Minutes).FirstOrDefault(),
                DailyRules.Marks(monday, nights.Where(n => n.Minutes >= DailyRules.SleepGoalMinutes).Select(n => DateOnly.FromDateTime(n.Day))));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Last night in minutes, by hand. False outside one to sixteen hours.</summary>
    public async Task<bool> SaveNightAsync(Guid userId, int minutes, CancellationToken cancellationToken = default)
        => minutes is >= 60 and <= 960 && await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into body_days (user_id, day, sleep_minutes) values (@UserId, @Day, @Minutes) on conflict (user_id, day) do update set sleep_minutes = excluded.sleep_minutes, updated_at = now()",
            new { UserId = userId, Day = Date(clock.Today), Minutes = minutes }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;
}
