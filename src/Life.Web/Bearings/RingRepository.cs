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
            var training = (await connection.QueryAsync<(DateTime Week, int Strength, int Zone2, int Intervals)>(Query(
                """
                select date_trunc('week', day)::date, count(distinct day) filter (where kind = 'strength')::int, coalesce(sum(zone2_minutes), 0)::int, count(*) filter (where kind = 'intervals')::int
                from workouts where user_id = @UserId and day >= @From group by 1
                """)).ConfigureAwait(false)).ToDictionary(r => DateOnly.FromDateTime(r.Week));
            var goal = Life.Web.Body.FoodRules.ProteinGoal(await connection.ExecuteScalarAsync<decimal?>(Query("select weight_kg from body_settings where user_id = @UserId")).ConfigureAwait(false));
            var food = (await connection.QueryAsync<(DateTime Week, int Days, int Reached)>(new CommandDefinition(
                """
                select date_trunc('week', day)::date, count(*)::int, count(*) filter (where protein >= @Goal)::int
                from (select day, sum((coalesce(protein, 0) + coalesce(protein_to, protein, 0)) / 2) as protein from meals where user_id = @UserId and day >= @From group by day) d group by 1
                """, new { range.UserId, range.From, Goal = goal }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToDictionary(r => DateOnly.FromDateTime(r.Week));
            var sleep = (await connection.QueryAsync<(DateTime Week, int Nights, int Good)>(new CommandDefinition(
                """
                select date_trunc('week', day)::date, count(*)::int, count(*) filter (where sleep_minutes >= @Good)::int
                from body_days where user_id = @UserId and day >= @From and sleep_minutes is not null group by 1
                """, new { range.UserId, range.From, Good = Life.Web.Whoop.WhoopRules.GoodSleepMinutes }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToDictionary(r => DateOnly.FromDateTime(r.Week));
            var rest = (await connection.QueryAsync<(DateTime Week, int Minutes)>(Query(
                "select date_trunc('week', day)::date, round(sum(seconds) / 60.0)::int from rest_sessions where user_id = @UserId and day >= @From group by 1")).ConfigureAwait(false))
                .ToDictionary(r => DateOnly.FromDateTime(r.Week), r => r.Minutes);
            // Weekly pots: within the frame when the week's spending stays under the amount plus last week's leftover (at most one amount).
            var pots = (await connection.QueryAsync<(Guid Id, int Amount, DateTime StartsOn)>(Query(
                "select id, amount_cents, starts_on from money_pots where user_id = @UserId and active and kind = 'week'")).ConfigureAwait(false)).ToList();
            var spent = (await connection.QueryAsync<(Guid PotId, DateTime Week, long Cents)>(new CommandDefinition(
                "select pot_id, date_trunc('week', day)::date, sum(cents)::bigint from money_bookings where user_id = @UserId and pot_id is not null and day >= @From group by 1, 2",
                new { range.UserId, From = range.From.AddDays(-7) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false))
                .ToDictionary(x => (x.PotId, DateOnly.FromDateTime(x.Week)), x => x.Cents);
            (int Total, int Within) PotsIn(DateOnly monday)
            {
                var live = pots.Where(p => DateOnly.FromDateTime(p.StartsOn) <= monday.AddDays(6)).ToList();
                var within = live.Count(p =>
                {
                    var carry = DateOnly.FromDateTime(p.StartsOn) < monday ? Math.Max(0, p.Amount - spent.GetValueOrDefault((p.Id, monday.AddDays(-7)))) : 0;
                    return !global::Life.Web.Money.MoneyRules.State(p.Amount, spent.GetValueOrDefault((p.Id, monday)), carry, 0).Over;
                });
                return (live.Count, within);
            }

            var peopleCount = await connection.ExecuteScalarAsync<int>(Query("select count(*)::int from people where user_id = @UserId")).ConfigureAwait(false);
            var contacts = (await connection.QueryAsync<(DateTime Week, int Minutes, int People)>(Query(
                "select date_trunc('week', day)::date, coalesce(sum(minutes), 0)::int, count(distinct person_id)::int from contacts where user_id = @UserId and day >= @From group by 1")).ConfigureAwait(false))
                .ToDictionary(c => DateOnly.FromDateTime(c.Week));
            var strengthGoal = await connection.ExecuteScalarAsync<int?>(Query("select sessions_per_week::int from training_plans where user_id = @UserId")).ConfigureAwait(false) ?? 0;
            var projectHours = await connection.ExecuteScalarAsync<decimal>(Query(
                "select coalesce(sum(hours_per_week), 0) from projects where user_id = @UserId and status = 'active'")).ConfigureAwait(false);

            return [.. mondays.Select(week =>
            {
                var d = done.GetValueOrDefault(week);
                var c = checkins.GetValueOrDefault(week);
                var data = new WeekData(d.Done, d.Social, focus.GetValueOrDefault(week), c.Mornings, c.Evenings,
                    life.Where(l => DateOnly.FromDateTime(l.Week) == week).ToDictionary(l => l.Area, l => (l.Prescribed, l.Done)))
                {
                    StrengthDays = training.GetValueOrDefault(week).Strength,
                    StrengthGoal = strengthGoal,
                    Zone2Minutes = training.GetValueOrDefault(week).Zone2,
                    Intervals = training.GetValueOrDefault(week).Intervals,
                    MealDays = food.GetValueOrDefault(week).Days,
                    ProteinDays = food.GetValueOrDefault(week).Reached,
                    SleepNights = sleep.GetValueOrDefault(week).Nights,
                    GoodNights = sleep.GetValueOrDefault(week).Good,
                    RestMinutes = rest.GetValueOrDefault(week),
                    People = peopleCount,
                    PeopleMinutes = contacts.GetValueOrDefault(week).Minutes,
                    PeopleContacted = contacts.GetValueOrDefault(week).People,
                    Pots = PotsIn(week).Total,
                    PotsWithin = PotsIn(week).Within,
                };
                var answers = feelings.GetValueOrDefault(week);
                var feeling = CompassRules.LifeAreas.ToDictionary(a => a.Code, a => answers?[a.Code] is JsonValue value && value.TryGetValue<int>(out var number) ? (int?)number : null);
                return RingRules.For(week, data, projectHours, feeling);
            })];
        }, cancellationToken);
}
