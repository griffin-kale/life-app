using Dapper;
using Life.Web.Configuration;
using Life.Web.Data;
using Life.Web.Security;

namespace Life.Web.Calendar;

public sealed record CalendarRow(string Href, string Name, string Color, bool Shown, string Kind);

public sealed record CalendarStatus(bool Available, DateTimeOffset? SyncedAt, string? Error, IReadOnlyList<CalendarRow> Calendars, DayPlan? Today);

/// <summary>
/// The iCloud calendar of the person who set Life up. Appointments stay in Life; Claude would only ever get <see cref="CalendarRules.CoachLines"/>.
/// Life fetches yesterday to nine days ahead and replaces what it holds for that window.
/// </summary>
public sealed class CalendarRepository(Database database, SecretFiles secrets, ICalDav dav, BerlinClock clock, TimeProvider time)
{
    public static readonly TimeSpan SyncEvery = TimeSpan.FromMinutes(30);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    /// <summary>The access on the server belongs to the person who set Life up.</summary>
    public async Task<Guid?> OwnerAsync(CancellationToken cancellationToken = default)
        => secrets.ICloud is null
            ? null
            : await database.InContextAsync([(DbContextKey.Worker, "calendar")], (connection, transaction) => connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
                "select owner_id from setup_state", transaction: transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);

    public async Task<bool> AvailableAsync(Guid userId, CancellationToken cancellationToken = default)
        => await OwnerAsync(cancellationToken).ConfigureAwait(false) == userId;

    public static DateTimeOffset DayStart(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Berlin.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>Fetches calendars and events. A failure is kept as its fixed sentence, never with content from iCloud.</summary>
    public async Task<string?> SyncAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await AvailableAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            return "Der Kalender ist nicht eingerichtet.";
        }

        var today = clock.Today;
        var from = DayStart(today.AddDays(-1));
        var to = DayStart(today.AddDays(9));
        try
        {
            var found = await dav.CalendarsAsync(cancellationToken).ConfigureAwait(false);
            var known = await database.AsUserAsync(userId, async (connection, transaction) =>
            {
                foreach (var calendar in found)
                {
                    await connection.ExecuteAsync(new CommandDefinition(
                        """
                        insert into calendars (user_id, href, name, color, kind) values (@UserId, @Href, @Name, @Color, @Kind)
                        on conflict (user_id, href) do update set name = excluded.name, color = excluded.color
                        """,
                        new { UserId = userId, calendar.Href, calendar.Name, calendar.Color, Kind = CalendarRules.GuessKind(calendar.Name) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                }

                await connection.ExecuteAsync(new CommandDefinition(
                    "delete from calendars where user_id = @UserId and not (href = any(@Hrefs))",
                    new { UserId = userId, Hrefs = found.Select(c => c.Href).ToArray() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                return (await connection.QueryAsync<string>(new CommandDefinition(
                    "select href from calendars where user_id = @UserId and shown", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            }, cancellationToken).ConfigureAwait(false);

            var fetched = new List<(string Href, Occurrence Occurrence)>();
            foreach (var href in known)
            {
                foreach (var ics in await dav.EventsAsync(href, from, to, cancellationToken).ConfigureAwait(false))
                {
                    fetched.AddRange(ICalendar.Parse(ics, from, to).Select(o => (href, o)));
                }
            }

            await database.AsUserAsync(userId, async (connection, transaction) =>
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "delete from appointments where user_id = @UserId and ends_at >= @From and starts_at <= @To",
                    new { UserId = userId, From = from, To = to }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                foreach (var (href, o) in fetched.Take(3000))
                {
                    await connection.ExecuteAsync(new CommandDefinition(
                        """
                        insert into appointments (user_id, calendar_href, uid, starts_at, ends_at, all_day, title)
                        values (@UserId, @Href, @Uid, @Start, @End, @AllDay, @Title) on conflict do nothing
                        """,
                        new { UserId = userId, Href = href, o.Uid, o.Start, o.End, o.AllDay, o.Title }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                }

                return await NoteAsync(connection, transaction, userId, null, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (CalendarException error)
        {
            await database.AsUserAsync(userId, (connection, transaction) => NoteAsync(connection, transaction, userId, error.Message, cancellationToken), cancellationToken).ConfigureAwait(false);
            return error.Message;
        }
    }

    public async Task<CalendarStatus> StatusAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var available = await AvailableAsync(userId, cancellationToken).ConfigureAwait(false);
        var (sync, calendars) = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var row = await connection.QuerySingleOrDefaultAsync<(DateTime? SyncedAt, string? Error)?>(new CommandDefinition(
                "select synced_at, error from calendar_sync where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var list = (await connection.QueryAsync<CalendarRow>(new CommandDefinition(
                "select href as Href, name as Name, color as Color, shown as Shown, kind as Kind from calendars where user_id = @UserId order by kind, name",
                new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
            return (row, list);
        }, cancellationToken).ConfigureAwait(false);
        var today = available && calendars.Any(c => c.Shown) ? CalendarRules.Plan(await AppointmentsAsync(userId, clock.Today, 1, cancellationToken).ConfigureAwait(false), clock.Today) : null;
        return new CalendarStatus(available, sync?.SyncedAt is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null, sync?.Error, calendars, today);
    }

    /// <summary>Appointments of the shown calendars from the start of a day for some days.</summary>
    public async Task<IReadOnlyList<Appointment>> AppointmentsAsync(Guid userId, DateOnly from, int days, CancellationToken cancellationToken = default)
    {
        var rows = await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<(DateTime Start, DateTime End, bool AllDay, string Title, string Kind)>(new CommandDefinition(
            """
            select a.starts_at, a.ends_at, a.all_day, a.title, c.kind from appointments a join calendars c on c.user_id = a.user_id and c.href = a.calendar_href
            where a.user_id = @UserId and c.shown and a.ends_at >= @From and a.starts_at < @To order by a.starts_at limit 500
            """,
            new { UserId = userId, From = DayStart(from), To = DayStart(from.AddDays(days)) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        static DateTimeOffset Utc(DateTime t) => new(DateTime.SpecifyKind(t, DateTimeKind.Utc));
        return [.. rows.Select(r => new Appointment(Utc(r.Start), Utc(r.End), r.AllDay, r.Title, r.Kind))];
    }

    public Task<int> SetShownAsync(Guid userId, string? href, bool shown, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update calendars set shown = @Shown where user_id = @UserId and href = @Href", new { UserId = userId, Href = href, Shown = shown }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public Task<int> SetKindAsync(Guid userId, string? href, string? kind, CancellationToken cancellationToken = default)
        => CalendarRules.Kinds.All(k => k.Code != kind)
            ? Task.FromResult(0)
            : database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                "update calendars set kind = @Kind where user_id = @UserId and href = @Href", new { UserId = userId, Href = href, Kind = kind }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    /// <summary>For the background: due when the last sync is half an hour old, between 6 and 22 o'clock.</summary>
    public async Task<bool> DueAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var hour = TimeZoneInfo.ConvertTime(time.GetUtcNow(), Berlin).Hour;
        if (hour is < 6 or >= 22)
        {
            return false;
        }

        var last = await database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition(
            "select synced_at from calendar_sync where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return last is null || new DateTimeOffset(DateTime.SpecifyKind(last.Value, DateTimeKind.Utc)) < time.GetUtcNow() - SyncEvery;
    }

    private Task<int> NoteAsync(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction, Guid userId, string? error, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into calendar_sync (user_id, synced_at, error) values (@UserId, @Now, @Error)
            on conflict (user_id) do update set synced_at = excluded.synced_at, error = excluded.error
            """,
            new { UserId = userId, Now = time.GetUtcNow().ToUniversalTime(), Error = error }, transaction, cancellationToken: cancellationToken));
}

/// <summary>Every 30 minutes between 6 and 22 o'clock, only when the calendar is set up. Only the kind of an error goes into the log.</summary>
public sealed class CalendarSyncService(CalendarRepository calendar, IConfiguration configuration, ILogger<CalendarSyncService> logger) : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> LogFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(4, "CalendarSyncFailed"), "Calendar round failed: {Kind}");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.Equals(configuration["Life:Calendar"], "off", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                if (await calendar.OwnerAsync(stoppingToken).ConfigureAwait(false) is { } owner && await calendar.DueAsync(owner, stoppingToken).ConfigureAwait(false))
                {
                    await calendar.SyncAsync(owner, stoppingToken).ConfigureAwait(false);
                }
            }
#pragma warning disable CA1031 // One failed round must not end the service.
            catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogFailure(logger, error.GetType().Name, null);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
