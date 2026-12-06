using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Checkins;
using Life.Web.Data;
using Life.Web.Money;
using Life.Web.Security;

namespace Life.Web.Bearings;

/// <summary>Milestones of one person: looked at when the compass is opened, stored on the day they are first reached.</summary>
public sealed class MilestoneRepository(Database database, MoneyRepository money, BerlinClock clock)
{
    /// <summary>All milestones with their day, and the names of those reached just now.</summary>
    public async Task<(IReadOnlyList<MilestoneState> All, IReadOnlyList<string> New)> UpdateAsync(Guid userId, IReadOnlyList<WeekRings> weeks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(weeks);
        var totals = await TotalsAsync(userId, weeks, cancellationToken).ConfigureAwait(false);
        var today = clock.Today;
        var reached = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var before = (await connection.QueryAsync<(string Code, DateTime Day)>(new CommandDefinition(
                "select code, reached_on from milestones where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false))
                .ToDictionary(r => r.Code, r => DateOnly.FromDateTime(r.Day), StringComparer.Ordinal);
            var fresh = MilestoneRules.NewlyReached(before.Keys.ToHashSet(StringComparer.Ordinal), totals);
            foreach (var code in fresh)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "insert into milestones (user_id, code, reached_on) values (@UserId, @Code, @Day) on conflict do nothing",
                    new { UserId = userId, Code = code, Day = today.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                before[code] = today;
            }

            return (before, fresh);
        }, cancellationToken).ConfigureAwait(false);
        return ([.. MilestoneRules.All.Select(m => new MilestoneState(m, reached.before.TryGetValue(m.Code, out var day) ? day : null))],
            [.. reached.fresh.Select(code => MilestoneRules.All.First(m => m.Code == code).Name)]);
    }

    private async Task<MilestoneTotals> TotalsAsync(Guid userId, IReadOnlyList<WeekRings> weeks, CancellationToken cancellationToken)
    {
        var counts = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var row = await connection.QuerySingleAsync<(int Strength, int RestMinutes, int Evenings, int Weeks, int Lever)>(new CommandDefinition(
                """
                select
                  (select count(distinct day)::int from workouts where user_id = @UserId and kind = 'strength'),
                  (select coalesce(sum(seconds), 0)::int / 60 from rest_sessions where user_id = @UserId),
                  (select count(*)::int from checkins where user_id = @UserId and kind = 'evening'),
                  (select count(*)::int from checkins where user_id = @UserId and kind = 'week'),
                  (select count(*)::int from items where user_id = @UserId and status = 'done' and (category = 'bottleneck' or leverage = 3))
                """,
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var answers = await connection.QueryAsync<string>(new CommandDefinition(
                "select answers::text from checkins where user_id = @UserId and kind = 'week'", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return (row, answers.Select(a => CheckinRules.Who5(JsonNode.Parse(a) as JsonObject)).Where(w => w is not null).DefaultIfEmpty(null).Max());
        }, cancellationToken).ConfigureAwait(false);

        var monday = clock.Today.AddDays(-(((int)clock.Today.DayOfWeek + 6) % 7));
        double Part(WeekRings week, string area, string name) => week.Parts[area].FirstOrDefault(p => p.Name == name)?.Actual ?? 0;
        var potsWithin = weeks.Count(w => w.Monday < monday && w.Parts["money"].FirstOrDefault(p => p.Name == "Töpfe im Rahmen") is { Goal: > 0 } pots && pots.Actual >= pots.Goal);
        var step = (await money.OverviewAsync(userId, cancellationToken).ConfigureAwait(false)).Current.Number;
        return new MilestoneTotals(counts.row.Strength, counts.row.RestMinutes, counts.row.Evenings, counts.row.Weeks, counts.Item2, counts.row.Lever,
            weeks.Count(w => w.AllClosed), potsWithin, step, (int)weeks.Select(w => Part(w, "body", "Tage mit Protein-Ziel")).DefaultIfEmpty(0).Max());
    }
}
