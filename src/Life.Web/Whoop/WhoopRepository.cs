using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Dapper;
using Life.Web.Auth;
using Life.Web.Configuration;
using Life.Web.Data;

namespace Life.Web.Whoop;

public sealed record WhoopStatus(bool Available, bool Linked, DateTimeOffset? SyncedAt, string? SyncError, IReadOnlyList<BodyDay> Days, string? Warning);

/// <summary>
/// The link to WHOOP of one person. Tokens exist in clear text only in memory, for one call.
/// Body values stay in Life and never go to Claude.
/// </summary>
public sealed class WhoopRepository(Database database, SecretFiles secrets, IWhoopApi api, SiteAddress site, TimeProvider time)
{
    public static readonly TimeSpan SyncEvery = TimeSpan.FromHours(3);
    private const int MaxPages = 10;

    public bool Available => secrets.Whoop is not null;

    public string RedirectUri => $"https://{site.Domain}/whoop/callback";

    /// <summary>Creates a one-time state and returns the address at WHOOP. Null when WHOOP is not set up.</summary>
    public async Task<string?> StartAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (secrets.Whoop is not { } whoop)
        {
            return null;
        }

        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "delete from oauth_states where user_id = @UserId and created_at < now() - @Lifetime", new { UserId = userId, Lifetime = WhoopRules.StateLifetime }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return await connection.ExecuteAsync(new CommandDefinition(
                "insert into oauth_states (state_hash, user_id, provider) values (@Hash, @UserId, 'whoop')", new { Hash = Hash(state), UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return WhoopRules.AuthorizeUrl(whoop.ClientId, RedirectUri, state);
    }

    /// <summary>
    /// The return from WHOOP. The state is used up whether the rest works or not. Returns the person's id when the link stands.
    /// </summary>
    public async Task<Guid?> FinishAsync(string? state, string? code, CancellationToken cancellationToken = default)
    {
        if (secrets.Whoop is not { } whoop || state is not { Length: >= 20 and <= 100 } || code is not { Length: > 0 and <= 2000 })
        {
            return null;
        }

        var hex = Convert.ToHexStringLower(Hash(state));
        var userId = await database.InContextAsync([(DbContextKey.OAuthState, hex)], (connection, transaction) => connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            "delete from oauth_states where state_hash = decode(@Hex, 'hex') and provider = 'whoop' and created_at > now() - @Lifetime returning user_id",
            new { Hex = hex, Lifetime = WhoopRules.StateLifetime }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        if (userId is not { } user || await api.ExchangeAsync(code, RedirectUri, cancellationToken).ConfigureAwait(false) is not { } tokens)
        {
            return null;
        }

        await database.AsUserAsync(user, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            """
            insert into whoop_links (user_id, access_token, refresh_token, expires_at)
            values (@UserId, @Access, @Refresh, @ExpiresAt)
            on conflict (user_id) do update set access_token = excluded.access_token, refresh_token = excluded.refresh_token,
              expires_at = excluded.expires_at, synced_at = null, sync_error = null, linked_at = now()
            """,
            new
            {
                UserId = user,
                Access = WhoopRules.Seal(whoop.TokenKey, user, tokens.Access),
                Refresh = WhoopRules.Seal(whoop.TokenKey, user, tokens.Refresh),
                ExpiresAt = time.GetUtcNow().AddSeconds(tokens.ExpiresInSeconds).ToUniversalTime(),
            }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        return user;
    }

    /// <summary>Ends the link. The body values already in Life stay.</summary>
    public Task<int> UnlinkAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from whoop_links where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public async Task<WhoopStatus> StatusAsync(Guid userId, DateOnly today, CancellationToken cancellationToken = default)
    {
        var (link, days) = await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var found = await connection.QuerySingleOrDefaultAsync<(DateTime? SyncedAt, string? SyncError)?>(new CommandDefinition(
                "select synced_at, sync_error from whoop_links where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            var rows = await connection.QueryAsync<(DateTime Day, int? SleepMinutes, short? SleepPerformance, short? Recovery, decimal? Hrv, short? RestingHr, decimal? Strain)>(new CommandDefinition(
                """
                select day, sleep_minutes, sleep_performance, recovery, hrv, resting_hr, strain from body_days
                where user_id = @UserId and day between @From and @Today order by day desc
                """, new { UserId = userId, From = today.AddDays(-6).ToDateTime(TimeOnly.MinValue), Today = today.ToDateTime(TimeOnly.MinValue) }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            return (found, rows.Select(r => new BodyDay(DateOnly.FromDateTime(r.Day), r.SleepMinutes, r.SleepPerformance, r.Recovery, r.Hrv, r.RestingHr, r.Strain)).ToList());
        }, cancellationToken).ConfigureAwait(false);
        var nights = days.Where(d => d.SleepMinutes is not null).Select(d => d.SleepMinutes).ToList();
        return new WhoopStatus(Available, link is not null, link?.SyncedAt is { } synced ? new DateTimeOffset(DateTime.SpecifyKind(synced, DateTimeKind.Utc)) : null, link?.SyncError, days, WhoopRules.SleepWarning(nights));
    }

    /// <summary>Who is due for a sync. The worker sees only ids and times.</summary>
    public async Task<IReadOnlyList<Guid>> DueAsync(CancellationToken cancellationToken = default)
        => Available
            ? [.. await database.InContextAsync([(DbContextKey.Worker, "whoop")], (connection, transaction) => connection.QueryAsync<Guid>(new CommandDefinition(
                "select user_id from whoop_links where synced_at is null or synced_at < now() - @Every order by synced_at nulls first limit 20",
                new { Every = SyncEvery }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)]
            : [];

    /// <summary>
    /// Fetches sleep, recovery, cycles, workouts and weight since the last sync (first time 30 days) and stores them.
    /// A failure is noted on the link as a short sentence without any answer from WHOOP.
    /// </summary>
    public async Task<bool> SyncAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (secrets.Whoop is not { } whoop)
        {
            return false;
        }

        var access = await AccessTokenAsync(whoop, userId, cancellationToken).ConfigureAwait(false);
        if (access.Token is null)
        {
            if (access.Linked)
            {
                await NoteAsync(userId, "WHOOP hat die Anmeldung nicht verlängert. Wenn das so bleibt, verbinde WHOOP neu.", cancellationToken).ConfigureAwait(false);
            }

            return false;
        }

        var since = (access.SyncedAt ?? time.GetUtcNow().AddDays(-30)).AddDays(-3);
        var sleeps = await CollectAsync("/v2/activity/sleep", since, access.Token, cancellationToken).ConfigureAwait(false);
        var recoveries = await CollectAsync("/v2/recovery", since, access.Token, cancellationToken).ConfigureAwait(false);
        var cycles = await CollectAsync("/v2/cycle", since, access.Token, cancellationToken).ConfigureAwait(false);
        var workouts = await CollectAsync("/v2/activity/workout", since, access.Token, cancellationToken).ConfigureAwait(false);
        if (sleeps is null || recoveries is null || cycles is null || workouts is null)
        {
            await NoteAsync(userId, "WHOOP hat nicht geantwortet. Life versucht es in drei Stunden wieder.", cancellationToken).ConfigureAwait(false);
            return false;
        }

        var weight = WhoopRules.Weight(await api.GetAsync("/v2/user/measurement/body", access.Token, cancellationToken).ConfigureAwait(false));
        var days = WhoopRules.Days(sleeps, recoveries, cycles);
        var units = WhoopRules.Workouts(workouts);
        await database.AsUserAsync(userId, async (connection, transaction) =>
        {
            foreach (var day in days)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    """
                    insert into body_days (user_id, day, sleep_minutes, sleep_performance, recovery, hrv, resting_hr, strain)
                    values (@UserId, @Day, @SleepMinutes, @SleepPerformance, @Recovery, @Hrv, @RestingHr, @Strain)
                    on conflict (user_id, day) do update set
                      sleep_minutes = coalesce(excluded.sleep_minutes, body_days.sleep_minutes),
                      sleep_performance = coalesce(excluded.sleep_performance, body_days.sleep_performance),
                      recovery = coalesce(excluded.recovery, body_days.recovery),
                      hrv = coalesce(excluded.hrv, body_days.hrv),
                      resting_hr = coalesce(excluded.resting_hr, body_days.resting_hr),
                      strain = coalesce(excluded.strain, body_days.strain),
                      updated_at = now()
                    """,
                    new { UserId = userId, Day = day.Day.ToDateTime(TimeOnly.MinValue), day.SleepMinutes, SleepPerformance = (short?)day.SleepPerformance, Recovery = (short?)day.Recovery, day.Hrv, RestingHr = (short?)day.RestingHr, day.Strain },
                    transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            foreach (var unit in units)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    """
                    insert into workouts (user_id, source, external_id, day, kind, minutes, zone2_minutes, strain, sport)
                    values (@UserId, 'whoop', @Id, @Day, @Kind, @Minutes, @Zone2Minutes, @Strain, @Sport)
                    on conflict (user_id, source, external_id) do update set day = excluded.day, kind = excluded.kind, minutes = excluded.minutes,
                      zone2_minutes = excluded.zone2_minutes, strain = excluded.strain, sport = excluded.sport
                    """,
                    new { UserId = userId, unit.Id, Day = unit.Day.ToDateTime(TimeOnly.MinValue), unit.Kind, unit.Minutes, unit.Zone2Minutes, unit.Strain, unit.Sport },
                    transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            if (weight is not null)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "insert into body_settings (user_id, weight_kg) values (@UserId, @Weight) on conflict (user_id) do update set weight_kg = excluded.weight_kg",
                    new { UserId = userId, Weight = weight }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            }

            return await connection.ExecuteAsync(new CommandDefinition(
                "update whoop_links set synced_at = @Now, sync_error = null where user_id = @UserId", new { UserId = userId, Now = time.GetUtcNow().ToUniversalTime() }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>A valid access token. Renews it under a row lock, so two syncs never use the same refresh token.</summary>
    private Task<(bool Linked, string? Token, DateTimeOffset? SyncedAt)> AccessTokenAsync(WhoopSecrets whoop, Guid userId, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, async (connection, transaction) =>
        {
            var link = await connection.QuerySingleOrDefaultAsync<(byte[] Access, byte[] Refresh, DateTime ExpiresAt, DateTime? SyncedAt)?>(new CommandDefinition(
                "select access_token, refresh_token, expires_at, synced_at from whoop_links where user_id = @UserId for update", new { UserId = userId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (link is not { } found)
            {
                return (false, (string?)null, (DateTimeOffset?)null);
            }

            DateTimeOffset? synced = found.SyncedAt is { } s ? new DateTimeOffset(DateTime.SpecifyKind(s, DateTimeKind.Utc)) : null;
            try
            {
                if (new DateTimeOffset(DateTime.SpecifyKind(found.ExpiresAt, DateTimeKind.Utc)) > time.GetUtcNow().AddMinutes(5))
                {
                    return (true, WhoopRules.Open(whoop.TokenKey, userId, found.Access), synced);
                }

                var refreshed = await api.RefreshAsync(WhoopRules.Open(whoop.TokenKey, userId, found.Refresh), cancellationToken).ConfigureAwait(false);
                if (refreshed is null)
                {
                    return (true, null, synced);
                }

                await connection.ExecuteAsync(new CommandDefinition(
                    "update whoop_links set access_token = @Access, refresh_token = @Refresh, expires_at = @ExpiresAt where user_id = @UserId",
                    new
                    {
                        UserId = userId,
                        Access = WhoopRules.Seal(whoop.TokenKey, userId, refreshed.Access),
                        Refresh = WhoopRules.Seal(whoop.TokenKey, userId, refreshed.Refresh),
                        ExpiresAt = time.GetUtcNow().AddSeconds(refreshed.ExpiresInSeconds).ToUniversalTime(),
                    }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                return (true, refreshed.Access, synced);
            }
            catch (CryptographicException)
            {
                // Another token key or a changed box: the link is unusable, the person links again.
                return (true, null, synced);
            }
        }, cancellationToken);

    private async Task<List<JsonObject>?> CollectAsync(string path, DateTimeOffset since, string token, CancellationToken cancellationToken)
    {
        var records = new List<JsonObject>();
        string? next = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var query = $"{path}?limit=25&start={Uri.EscapeDataString(since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture))}"
                + (next is null ? "" : "&nextToken=" + Uri.EscapeDataString(next));
            if (await api.GetAsync(query, token, cancellationToken).ConfigureAwait(false) is not { } answer)
            {
                return null;
            }

            if (answer["records"] is JsonArray list)
            {
                records.AddRange(list.OfType<JsonObject>());
            }

            next = answer["next_token"] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length is > 0 and <= 500 ? text : null;
            if (next is null)
            {
                break;
            }
        }

        return records;
    }

    private Task<int> NoteAsync(Guid userId, string sentence, CancellationToken cancellationToken)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "update whoop_links set sync_error = @Sentence, synced_at = @Now where user_id = @UserId", new { UserId = userId, Sentence = sentence, Now = time.GetUtcNow().ToUniversalTime() }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    private static byte[] Hash(string state) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(state));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Every three hours, only when WHOOP is set up. Only the kind of an error goes into the log.</summary>
public sealed class WhoopSyncService(WhoopRepository whoop, IConfiguration configuration, ILogger<WhoopSyncService> logger) : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> LogFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(3, "WhoopSyncFailed"), "WHOOP round failed: {Kind}");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!whoop.Available || string.Equals(configuration["Life:Whoop"], "off", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try
            {
                foreach (var userId in await whoop.DueAsync(stoppingToken).ConfigureAwait(false))
                {
                    await whoop.SyncAsync(userId, stoppingToken).ConfigureAwait(false);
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
