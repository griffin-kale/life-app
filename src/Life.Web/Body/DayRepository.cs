using Dapper;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Body;

/// <summary>What the movement row offers today.</summary>
public sealed record MovePlan(string Code, string Name, int Minutes);

/// <summary>Movement, rest, family and sleep of one day.</summary>
public sealed record DailyView(MovePlan Move, bool Moved, bool Rested, bool Family, int? SleepMinutes)
{
    public bool Slept => SleepMinutes >= DailyRules.SleepGoalMinutes;
}

/// <summary>
/// The daily part of Heute (Peter, 24.12.2026): three times strength and once intervals a week, walking on the other days,
/// ten minutes of rest in the evening, seven hours of sleep. Pure, without a database.
/// </summary>
public static class DailyRules
{
    public const int SleepGoalMinutes = 7 * 60;
    public const int RestMinutes = 10;
    public const int FamilyMinutes = 10;

    public static readonly MovePlan Strength = new("strength", "Kraft", 40);
    public static readonly MovePlan Intervals = new("intervals", "Intervalle", 40);
    public static readonly MovePlan Walk = new("walk", "Gehen", 30);

    /// <summary>Strength on a training day until the week's goal is met, intervals once at the weekend, else a walk. A missed day is not made up for.</summary>
    public static MovePlan Plan(DateOnly today, int sessionsPerWeek, int strengthDays, int intervals)
        => strengthDays < sessionsPerWeek && TrainingRules.IsTrainingDay(sessionsPerWeek, today) ? Strength
            : intervals == 0 && today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? Intervals
            : Walk;

    /// <summary>"7:10".</summary>
    public static string Clock(int minutes) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{minutes / 60}:{minutes % 60:00}");
}

/// <summary>Reads the day for Heute, takes back a tick and keeps a night entered by hand. Nothing of it goes to Claude.</summary>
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
            var rested = await connection.ExecuteScalarAsync<bool>(Query("select exists (select 1 from rest_sessions where user_id = @UserId and day = @To)")).ConfigureAwait(false);
            var family = await connection.ExecuteScalarAsync<bool>(Query("select exists (select 1 from family_days where user_id = @UserId and day = @To)")).ConfigureAwait(false);
            var night = await connection.ExecuteScalarAsync<int?>(Query("select sleep_minutes from body_days where user_id = @UserId and day = @To")).ConfigureAwait(false);
            return new DailyView(
                DailyRules.Plan(today, sessions, workouts.Where(w => w.Kind == "strength").Select(w => w.Day).Distinct().Count(), workouts.Count(w => w.Kind == "intervals")),
                workouts.Any(w => DateOnly.FromDateTime(w.Day) == today), rested, family, night);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A tick taken back: the newest movement of today entered in Life. A strength session with its sets and WHOOP stay.</summary>
    public Task<int> UndoMoveAsync(Guid userId, CancellationToken cancellationToken = default)
        => DeleteNewestAsync(userId, "delete from workouts where id = (select id from workouts where user_id = @UserId and day = @Day and source = 'life' and sets is null order by created_at desc limit 1)", cancellationToken);

    /// <summary>A tick taken back: the newest rest of today.</summary>
    public Task<int> UndoRestAsync(Guid userId, CancellationToken cancellationToken = default)
        => DeleteNewestAsync(userId, "delete from rest_sessions where id = (select id from rest_sessions where user_id = @UserId and day = @Day order by created_at desc limit 1)", cancellationToken);

    /// <summary>Ticks the family time of today. A second tick on the same day changes nothing.</summary>
    public Task<int> LogFamilyAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into family_days (user_id, day) values (@UserId, @Day) on conflict do nothing",
            new { UserId = userId, Day = Date(clock.Today) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>A tick taken back: the family time of today.</summary>
    public Task<int> UndoFamilyAsync(Guid userId, CancellationToken cancellationToken = default)
        => DeleteNewestAsync(userId, "delete from family_days where user_id = @UserId and day = @Day", cancellationToken);

    private Task<int> DeleteNewestAsync(Guid userId, string sql, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            sql, new { UserId = userId, Day = Date(clock.Today) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>Last night in minutes, by hand. False outside one to sixteen hours.</summary>
    public async Task<bool> SaveNightAsync(Guid userId, int minutes, CancellationToken cancellationToken = default)
        => minutes is >= 60 and <= 960 && await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into body_days (user_id, day, sleep_minutes) values (@UserId, @Day, @Minutes) on conflict (user_id, day) do update set sleep_minutes = excluded.sleep_minutes, updated_at = now()",
            new { UserId = userId, Day = Date(clock.Today), Minutes = minutes }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;
}
