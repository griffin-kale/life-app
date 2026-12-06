using Dapper;
using Life.Web.Data;
using Life.Web.Projects;
using Life.Web.Security;
using Npgsql;

namespace Life.Web.People;

public sealed class Person
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public string Circle { get; set; } = "friends";

    public DateOnly? Birthday { get; set; }

    public int RhythmDays { get; set; }

    public DateOnly Added { get; set; }

    public DateOnly? Last { get; set; }

    public int Minutes { get; set; }

    public int WeekMinutes { get; set; }

    public int Count { get; set; }
}

public sealed record PersonState(Person Person, int Since, bool Due, double Hours, int? UntilBirthday, (string Stage, int? Next)? Friendship)
{
    public string SinceText => PeopleRules.Since(Person.Last, Since);
}

public sealed record PeopleOverview(IReadOnlyList<PersonState> All, IReadOnlyList<string> Suggestions, int WeekMinutes, int FamilyMinutes)
{
    public IReadOnlyList<PersonState> Due => [.. All.Where(p => p.Due).OrderByDescending(p => (double)p.Since / p.Person.RhythmDays)];

    public IReadOnlyList<PersonState> Birthdays => [.. All.Where(p => p.UntilBirthday is <= 14).OrderBy(p => p.UntilBirthday)];
}

/// <summary>
/// People and contacts. A person's name is also a protected name, so it reaches Claude only as a placeholder.
/// Life counts a mention in an entry as a contact, by itself, without Claude.
/// </summary>
public sealed class PeopleRepository(Database database, BerlinClock clock)
{
    public async Task<PeopleOverview> OverviewAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var people = (await connection.QueryAsync<Person>(new CommandDefinition(
                """
                select p.id as Id, p.name as Name, p.circle as Circle, p.birthday as Birthday, p.rhythm_days::int as RhythmDays,
                  (p.created_at at time zone 'Europe/Berlin')::date as Added, max(c.day) as Last,
                  coalesce(sum(c.minutes), 0)::int as Minutes, coalesce(sum(c.minutes) filter (where c.day >= @Monday), 0)::int as WeekMinutes, count(c.id)::int as Count
                from people p left join contacts c on c.person_id = p.id and c.user_id = p.user_id
                where p.user_id = @UserId group by p.id order by p.name
                """,
                new { UserId = userId, Monday = monday.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            var known = people.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var learned = (await connection.QueryAsync<string>(new CommandDefinition(
                "select name from protected_names where user_id = @UserId and kind = 'person' and origin = 'learned' order by created_at desc limit 40",
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).Where(n => !known.Contains(n)).Take(12).ToList();
            var states = people.Select(p =>
            {
                var (since, due) = PeopleRules.Due(p.Last, p.Added, p.RhythmDays, today);
                var hours = Math.Round(p.Minutes / 60.0, 1);
                return new PersonState(p, since, due, hours, p.Birthday is { } birthday ? PeopleRules.UntilBirthday(birthday, today) : null, p.Circle == "friends" ? PeopleRules.Friendship(hours) : null);
            }).ToList();
            return new PeopleOverview(states, learned, people.Sum(p => p.WeekMinutes), people.Where(p => p.Circle == "family").Sum(p => p.WeekMinutes));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds a person and protects the name from then on. Returns a sentence when it does not work.</summary>
    public async Task<string?> AddAsync(Guid userId, string? name, string? circle, CancellationToken cancellationToken = default)
    {
        var clean = ProjectRules.Clean(name, 60);
        if (clean.Length < 2)
        {
            return "Schreib einen Namen mit mindestens zwei Buchstaben.";
        }

        if (PeopleRules.Circles.All(c => c.Code != circle))
        {
            return "Wähl einen Kreis.";
        }

        try
        {
            await database.AsUserAsync(userId, async (connection, transaction) =>
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "insert into people (user_id, name, circle, rhythm_days) values (@UserId, @Name, @Circle, @Rhythm)",
                    new { UserId = userId, Name = clean, Circle = circle, Rhythm = (short)PeopleRules.Circles.First(c => c.Code == circle).Rhythm }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                return await connection.ExecuteAsync(new CommandDefinition(
                    "insert into protected_names (user_id, name, kind, origin) values (@UserId, @Name, 'person', 'manual') on conflict (user_id, name) do nothing",
                    new { UserId = userId, Name = clean }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return $"{clean} steht schon in deiner Liste.";
        }

        return null;
    }

    public Task<int> SetCircleAsync(Guid userId, Guid id, string? circle, CancellationToken cancellationToken = default)
        => PeopleRules.Circles.All(c => c.Code != circle) ? Task.FromResult(0) : UpdateAsync(userId, id, "update people set circle = @Value where id = @Id and user_id = @UserId", circle!, cancellationToken);

    public Task<int> SetRhythmAsync(Guid userId, Guid id, int days, CancellationToken cancellationToken = default)
        => PeopleRules.Rhythms.All(r => r.Days != days) ? Task.FromResult(0) : UpdateAsync(userId, id, "update people set rhythm_days = @Value::smallint where id = @Id and user_id = @UserId", days, cancellationToken);

    /// <summary>Sets or clears the birthday. Null clears it.</summary>
    public Task<int> SetBirthdayAsync(Guid userId, Guid id, DateOnly? birthday, CancellationToken cancellationToken = default)
        => birthday is { } day && (day.Year < 1900 || day > clock.Today)
            ? Task.FromResult(0)
            : UpdateAsync(userId, id, "update people set birthday = @Value::date where id = @Id and user_id = @UserId", birthday?.ToDateTime(TimeOnly.MinValue), cancellationToken);

    /// <summary>Removes the person with all contacts. The protected name stays, so the name stays masked.</summary>
    public Task<int> RemoveAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from people where id = @Id and user_id = @UserId", new { UserId = userId, Id = id }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>A contact today: meet (1 or 3 hours), call (20 minutes) or message.</summary>
    public Task<bool> ContactAsync(Guid userId, Guid id, string? choice, CancellationToken cancellationToken = default)
    {
        var found = PeopleRules.Contacts.FirstOrDefault(c => c.Code == choice);
        return found.Code is null
            ? Task.FromResult(false)
            : database.AsUserAsync(userId, async (connection, transaction) => await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into contacts (person_id, user_id, day, kind, minutes)
                select id, user_id, @Day, @Kind, @Minutes from people where id = @Id and user_id = @UserId
                """,
                new { UserId = userId, Id = id, Day = clock.Today.ToDateTime(TimeOnly.MinValue), Kind = found.Code.StartsWith("meet", StringComparison.Ordinal) ? "meet" : found.Code, found.Minutes },
                transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) == 1, cancellationToken);
    }

    /// <summary>Notes a contact for every known person an entry names. Called inside the transaction that keeps the entry.</summary>
    public static async Task<int> RecordMentionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, Guid itemId, string text, DateOnly today, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var people = await connection.QueryAsync<(Guid Id, string Name)>(new CommandDefinition(
            "select id, name from people where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var count = 0;
        foreach (var (id, _) in PeopleRules.Mentioned(text, people, p => p.Name))
        {
            count += await connection.ExecuteAsync(new CommandDefinition(
                "insert into contacts (person_id, user_id, day, kind, item_id) values (@Id, @UserId, @Day, 'item', @ItemId) on conflict do nothing",
                new { Id = id, UserId = userId, Day = today.ToDateTime(TimeOnly.MinValue), ItemId = itemId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        return count;
    }

    /// <summary>Runs one of the fixed update statements above.</summary>
    private Task<int> UpdateAsync(Guid userId, Guid id, string sql, object? value, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            sql, new { UserId = userId, Id = id, Value = value }, transaction, cancellationToken: cancellationToken)), cancellationToken);
}
