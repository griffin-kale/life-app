using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Checkins;
using Life.Web.Compass;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Bearings;

/// <summary>Reads the last eight weeks for the compass. Everything comes from data Life already has; nothing here goes to Claude.</summary>
public sealed class RingRepository(Database database, BerlinClock clock)
{
    public Task<IReadOnlyList<WeekRings>> WeeksAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync<IReadOnlyList<WeekRings>>(userId, async (connection, transaction) =>
        {
            var monday = CheckinRules.DayFor("week", clock.Today);
            var mondays = Enumerable.Range(0, RingRules.Weeks).Select(i => monday.AddDays(-7 * (RingRules.Weeks - 1 - i))).ToList();
            var range = new { UserId = userId, From = mondays[0].ToDateTime(TimeOnly.MinValue) };
            CommandDefinition Query(string sql) => new(sql, range, transaction, cancellationToken: cancellationToken);

            var done = (await connection.QueryAsync<(DateTime Week, int Done, int Social)>(Query(
                """
                select date_trunc('week', (done_at at time zone 'Europe/Berlin')::date)::date, count(*)::int, count(*) filter (where wealth_kind = 'social')::int
                from items where user_id = @UserId and status = 'done' and (done_at at time zone 'Europe/Berlin')::date >= @From group by 1
                """)).ConfigureAwait(false)).ToDictionary(r => DateOnly.FromDateTime(r.Week));
            var focus = (await connection.QueryAsync<(DateTime Week, int Minutes)>(Query(
                """
                select date_trunc('week', (started_at at time zone 'Europe/Berlin')::date)::date, coalesce(sum(minutes), 0)::int
                from focus_blocks where user_id = @UserId and (started_at at time zone 'Europe/Berlin')::date >= @From group by 1
                """)).ConfigureAwait(false)).ToDictionary(r => DateOnly.FromDateTime(r.Week), r => r.Minutes);
            var checkins = (await connection.QueryAsync<(DateTime Week, int Mornings, int Evenings)>(Query(
                """
                select date_trunc('week', day)::date, count(*) filter (where kind = 'morning')::int, count(*) filter (where kind = 'evening')::int
                from checkins where user_id = @UserId and day >= @From group by 1
                """)).ConfigureAwait(false)).ToDictionary(r => DateOnly.FromDateTime(r.Week));
            var life = (await connection.QueryAsync<(DateTime Week, string Area, int Prescribed, int Done)>(Query(
                """
                select date_trunc('week', day)::date, area, count(*)::int, count(*) filter (where done)::int
                from challenge_life_tasks where user_id = @UserId and day >= @From group by 1, 2
                """)).ConfigureAwait(false)).ToList();
            var feelings = (await connection.QueryAsync<(DateTime Day, string Answers)>(Query(
                "select day, answers::text from checkins where user_id = @UserId and kind = 'week' and day >= @From")).ConfigureAwait(false))
                .ToDictionary(r => DateOnly.FromDateTime(r.Day), r => JsonNode.Parse(r.Answers) as JsonObject);
            var projectHours = await connection.ExecuteScalarAsync<decimal>(Query(
                "select coalesce(sum(hours_per_week), 0) from projects where user_id = @UserId and status = 'active'")).ConfigureAwait(false);

            return [.. mondays.Select(week =>
            {
                var d = done.GetValueOrDefault(week);
                var c = checkins.GetValueOrDefault(week);
                var data = new WeekData(d.Done, d.Social, focus.GetValueOrDefault(week), c.Mornings, c.Evenings,
                    life.Where(l => DateOnly.FromDateTime(l.Week) == week).ToDictionary(l => l.Area, l => (l.Prescribed, l.Done)));
                var answers = feelings.GetValueOrDefault(week);
                var feeling = CompassRules.LifeAreas.ToDictionary(a => a.Code, a => answers?[a.Code] is JsonValue value && value.TryGetValue<int>(out var number) ? (int?)number : null);
                return RingRules.For(week, data, projectHours, feeling);
            })];
        }, cancellationToken);
}
