using Dapper;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Security;
using Npgsql;

namespace Life.Web.Seasons;

/// <summary>The challenge of one person: one open at a time, marks only for today, jokers by the rules.</summary>
public sealed class ChallengeRepository(Database database, BerlinClock clock, Life.Web.Claude.ClaudeClient claude)
{
    /// <summary>The open challenge with standards, jokers and marks. Null when there is none.</summary>
    public Task<Challenge?> OpenAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => LoadAsync(connection, transaction, userId, false, cancellationToken), cancellationToken);

    public Task<Guid> StartAsync(Guid userId, string? name, int days, DateOnly startsOn, IEnumerable<string?> standards, CancellationToken cancellationToken = default)
        => StartAsync(userId, name, days, startsOn, standards, [], cancellationToken);

    /// <summary>Starts a challenge. <paramref name="focus"/> runs alongside <paramref name="standards"/>: true makes that standard count by focus blocks.</summary>
    public Task<Guid> StartAsync(Guid userId, string? name, int days, DateOnly startsOn, IEnumerable<string?> standards, IReadOnlyList<bool> focus, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(name, ChallengeRules.MaxName);
        if (clean.Length < 2)
        {
            throw new SeasonRuleException("Gib der Challenge einen Namen.");
        }

        if (!ChallengeRules.Lengths.Contains(days))
        {
            throw new SeasonRuleException("Diese Länge gibt es nicht.");
        }

        var today = clock.Today;
        if (startsOn < today || startsOn > today.AddDays(1))
        {
            throw new SeasonRuleException("Eine Challenge startet heute oder morgen.");
        }

        var raw = standards.ToList();
        var names = ChallengeRules.CheckStandards(raw);
        var focusNames = raw.Select((n, i) => (Name: ProjectRules.Clean(n, ChallengeRules.MaxStandardName), Focus: i < focus.Count && focus[i]))
            .Where(x => x.Focus).Select(x => x.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return GuardedAsync(userId, async (connection, transaction) =>
        {
            var id = await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(
                "insert into challenges (user_id, name, starts_on, days, jokers) values (@UserId, @Name, @StartsOn, @Days, @Jokers) returning id",
                new { UserId = userId, Name = clean, StartsOn = Date(startsOn), Days = days, Jokers = ChallengeRules.JokersFor(days) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            for (var position = 0; position < names.Count; position++)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "insert into challenge_standards (challenge_id, user_id, name, kind, position) values (@Id, @UserId, @Name, @Kind, @Position)",
                    new { Id = id, UserId = userId, Name = names[position], Kind = focusNames.Contains(names[position]) ? "focus" : "check", Position = position }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return id;
        }, cancellationToken);
    }

    /// <summary>Marks a standard for today: 0 empty, 1 half, 2 full. False outside the challenge days and for foreign standards.</summary>
    public Task<bool> MarkAsync(Guid userId, Guid standardId, int value, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var today = clock.Today;
            if (await LoadAsync(connection, transaction, userId, true, cancellationToken).ConfigureAwait(false) is not { } challenge
                || challenge.Standards.All(s => s.Id != standardId)
                || ChallengeRules.DayNumber(challenge.StartsOn, today, challenge.JokerDays, challenge.Days) < 1
                || value is < 0 or > 2)
            {
                return false;
            }

            if (value == 0)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "delete from challenge_marks where standard_id = @Id and user_id = @UserId and day = @Day",
                    new { Id = standardId, UserId = userId, Day = Date(today) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                return true;
            }

            await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into challenge_marks (standard_id, user_id, day, value) values (@Id, @UserId, @Day, @Value)
                on conflict (standard_id, day) do update set value = excluded.value
                """,
                new { Id = standardId, UserId = userId, Day = Date(today), Value = (short)value }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>
    /// Makes sure today has its five life tasks. Claude prescribes them once per day; without a usable answer the fixed tasks step in.
    /// The prompt carries the day number, the weekday and the last days' tasks, nothing else. Does nothing outside the challenge days.
    /// </summary>
    public async Task PrescribeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        if (await OpenAsync(userId, cancellationToken).ConfigureAwait(false) is not { } challenge
            || ChallengeRules.DayNumber(challenge.StartsOn, today, challenge.JokerDays, challenge.Days) is not (>= 1 and var number)
            || challenge.Life.ContainsKey(today))
        {
            return;
        }

        var recent = challenge.Life.Where(l => l.Key >= today.AddDays(-3)).SelectMany(l => l.Value).Select(t => t.Text);
        System.Text.Json.Nodes.JsonObject? answer = null;
        try
        {
            answer = await claude.AskJsonAsync(userId, LifeTaskRules.Prompt(number, challenge.Days, clock.Weekday, recent), Life.Web.Claude.ClaudeModel.Fast, 400, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is Life.Web.Claude.ClaudeUnavailableException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // The fixed tasks step in below.
        }

        var tasks = LifeTaskRules.Check(answer, number);
        await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            foreach (var (area, text) in tasks)
            {
                // A second request for the same day changes nothing: the first prescription stands.
                await connection.ExecuteAsync(new CommandDefinition(
                    "insert into challenge_life_tasks (challenge_id, user_id, day, area, text) values (@Id, @UserId, @Day, @Area, @Text) on conflict do nothing",
                    new { challenge.Id, UserId = userId, Day = Date(today), Area = area, Text = text }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ticks a life task of today, or takes the tick back. False when there is none for today.</summary>
    public Task<bool> TickLifeAsync(Guid userId, string? area, bool done, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) => await connection.ExecuteAsync(new CommandDefinition(
            """
            update challenge_life_tasks t set done = @Done
            from challenges c
            where c.id = t.challenge_id and c.user_id = @UserId and c.ended_on is null and t.user_id = @UserId and t.day = @Day and t.area = @Area
              and not exists (select 1 from challenge_jokers j where j.challenge_id = c.id and j.day = @Day)
            """,
            new { UserId = userId, Day = Date(clock.Today), Area = area, Done = done }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1, cancellationToken);

    /// <summary>Closes today with one sentence and what slowed it down. Both are optional; a second close replaces the first. False outside the challenge days.</summary>
    public Task<bool> CloseDayAsync(Guid userId, string? note, IEnumerable<string>? brakes, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var today = clock.Today;
            if (await LoadAsync(connection, transaction, userId, true, cancellationToken).ConfigureAwait(false) is not { } challenge
                || ChallengeRules.DayNumber(challenge.StartsOn, today, challenge.JokerDays, challenge.Days) < 1)
            {
                return false;
            }

            await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into challenge_days (challenge_id, user_id, day, note, brakes) values (@Id, @UserId, @Day, @Note, @Brakes)
                on conflict (challenge_id, day) do update set note = excluded.note, brakes = excluded.brakes, closed_at = now()
                """,
                new { challenge.Id, UserId = userId, Day = Date(today), Note = ProjectRules.Clean(note, LifeTaskRules.MaxNote), Brakes = LifeTaskRules.CheckBrakes(brakes).ToArray() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Sets or takes back a joker. Marks of a day that becomes a joker stay stored but no longer count.</summary>
    public Task<bool> JokerAsync(Guid userId, DateOnly day, bool set, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            if (await LoadAsync(connection, transaction, userId, true, cancellationToken).ConfigureAwait(false) is not { } challenge)
            {
                return false;
            }

            if (ChallengeRules.JokerError(challenge, day, clock.Today, clock.MinuteOfDay, set) is { } error)
            {
                throw new SeasonRuleException(error);
            }

            await connection.ExecuteAsync(new CommandDefinition(
                set
                    ? "insert into challenge_jokers (challenge_id, user_id, day) values (@Id, @UserId, @Day)"
                    : "delete from challenge_jokers where challenge_id = @Id and user_id = @UserId and day = @Day",
                new { challenge.Id, UserId = userId, Day = Date(day) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Closes the open challenge today. Its days stay stored.</summary>
    public Task<int> EndAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update challenges set ended_on = @Today where user_id = @UserId and ended_on is null",
            new { UserId = userId, Today = Date(clock.Today) }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public async Task<IReadOnlyList<string>> ContextLinesAsync(Guid userId, CancellationToken cancellationToken = default)
        => await OpenAsync(userId, cancellationToken).ConfigureAwait(false) is { } challenge ? ChallengeRules.ContextLines(challenge, clock.Today) : [];

    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    private static async Task<Challenge?> LoadAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, bool forUpdate, CancellationToken cancellationToken)
    {
        var row = await connection.QueryFirstOrDefaultAsync<(Guid Id, string Name, DateTime StartsOn, int Days, int Jokers)?>(new CommandDefinition(
            forUpdate
                ? "select id, name, starts_on, days, jokers from challenges where user_id = @UserId and ended_on is null for update"
                : "select id, name, starts_on, days, jokers from challenges where user_id = @UserId and ended_on is null",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (row is not { } challenge)
        {
            return null;
        }

        var standards = await connection.QueryAsync<(Guid Id, string Name, string Kind)>(new CommandDefinition(
            "select id, name, kind from challenge_standards where challenge_id = @Id and user_id = @UserId order by position, id",
            new { challenge.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var jokers = await connection.QueryAsync<DateTime>(new CommandDefinition(
            "select day from challenge_jokers where challenge_id = @Id and user_id = @UserId order by day",
            new { challenge.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var marks = await connection.QueryAsync<(Guid StandardId, DateTime Day, short Value)>(new CommandDefinition(
            """
            select m.standard_id, m.day, m.value from challenge_marks m join challenge_standards s on s.id = m.standard_id
            where s.challenge_id = @Id and m.user_id = @UserId
            """,
            new { challenge.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var life = await connection.QueryAsync<(DateTime Day, string Area, string Text, bool Done)>(new CommandDefinition(
            "select day, area, text, done from challenge_life_tasks where challenge_id = @Id and user_id = @UserId",
            new { challenge.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var closed = await connection.QueryAsync<(DateTime Day, string Note, string[] Brakes)>(new CommandDefinition(
            "select day, note, brakes from challenge_days where challenge_id = @Id and user_id = @UserId",
            new { challenge.Id, UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        // Focus standards count fixed blocks with enough focus, on top of what was marked by hand. Two make a full day.
        var phases = (await connection.QueryAsync<(Guid StandardId, DateTime Day, int Count)>(new CommandDefinition(
            """
            select f.standard_id, (f.started_at at time zone 'Europe/Berlin')::date, count(*)::int
            from focus_blocks f join challenge_standards s on s.id = f.standard_id and s.user_id = f.user_id
            where s.challenge_id = @Id and f.user_id = @UserId and s.kind = 'focus' and f.kind = 'block' and f.ended_at is not null and f.minutes >= @Phase
            group by 1, 2
            """,
            new { challenge.Id, UserId = userId, Phase = Life.Web.Projects.BlockRules.PhaseMinutes }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false))
            .ToDictionary(p => (p.StandardId, DateOnly.FromDateTime(p.Day)), p => p.Count);
        var hand = marks.ToDictionary(m => (m.StandardId, DateOnly.FromDateTime(m.Day)), m => (int)m.Value);
        var merged = hand.Keys.Union(phases.Keys).ToDictionary(k => k, k => Math.Min(2, hand.GetValueOrDefault(k) + phases.GetValueOrDefault(k)));
        return new Challenge(challenge.Id, challenge.Name, DateOnly.FromDateTime(challenge.StartsOn), challenge.Days, challenge.Jokers,
            [.. standards.Select(s => new Standard(s.Id, s.Name, s.Kind))],
            [.. jokers.Select(DateOnly.FromDateTime)],
            merged)
        {
            Hand = hand,
            Phases = phases,
            // Always in the fixed order of the areas, whatever order the rows come in.
            Life = life.GroupBy(l => DateOnly.FromDateTime(l.Day)).ToDictionary(g => g.Key,
                g => (IReadOnlyList<LifeTask>)[.. LifeTaskRules.Areas.SelectMany(a => g.Where(l => l.Area == a.Code)).Select(l => new LifeTask(l.Area, l.Text, l.Done))]),
            Closed = closed.ToDictionary(c => DateOnly.FromDateTime(c.Day), c => new DayClose(c.Note, c.Brakes)),
        };
    }

    private async Task<T> GuardedAsync<T>(Guid userId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await database.AsUserAsync(userId, work, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation && error.ConstraintName == "challenges_one_open")
        {
            throw new SeasonRuleException(ChallengeRules.OpenMessage);
        }
        catch (PostgresException error) when (error.SqlState == "LF002")
        {
            throw new SeasonRuleException(ChallengeRules.StandardLimitMessage);
        }
    }
}
