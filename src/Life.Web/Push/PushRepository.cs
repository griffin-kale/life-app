using System.Net;
using System.Security.Cryptography;
using Dapper;
using Life.Web.Checkins;
using Life.Web.Coach;
using Life.Web.Configuration;
using Life.Web.Data;
using Life.Web.Security;
using Npgsql;

namespace Life.Web.Push;

public enum PushResult
{
    Sent,
    Gone,
    Failed,
}

/// <summary>Sends one encrypted message to one device. Tests replace it.</summary>
public interface IPushSender
{
    bool Available { get; }

    string? PublicKey { get; }

    Task<PushResult> SendAsync(PushSubscription subscription, PushMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// The real sender: one POST to the device's push service, body encrypted after RFC 8291, signed with VAPID.
/// Only to the push services of the big vendors, no redirects, no cookies, ten seconds at most.
/// </summary>
public sealed class WebPushSender : IPushSender, IDisposable
{
    private readonly ECDsa? key;
    private readonly HttpClient http;
    private readonly string subject;
    private readonly TimeProvider time;

    public WebPushSender(SecretFiles secrets, IConfiguration configuration, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(configuration);
        key = secrets.VapidPrivateKey is { } scalar ? PushRules.VapidKey(scalar) : null;
        subject = "https://" + (configuration["Life:Domain"] ?? "localhost");
        this.time = time;
#pragma warning disable CA2000 // The client owns the handler and is disposed with this sender.
        http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5) }, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
#pragma warning restore CA2000
    }

    public bool Available => key is not null;

    public string? PublicKey => key is null ? null : PushRules.PublicKey(key);

    public async Task<PushResult> SendAsync(PushSubscription subscription, PushMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (key is null || !PushRules.EndpointOk(subscription.Endpoint))
        {
            return PushResult.Failed;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(subscription.Endpoint))
        {
            Content = new ByteArrayContent(PushRules.Encrypt(PushRules.Payload(message), subscription.P256dh, subscription.Auth)),
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("Authorization", PushRules.Vapid(key, subscription.Endpoint, subject, time.GetUtcNow()));
        request.Headers.Add("TTL", "21600");
        request.Headers.Add("Urgency", "normal");
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? PushResult.Sent : response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone ? PushResult.Gone : PushResult.Failed;
        }
        catch (HttpRequestException)
        {
            return PushResult.Failed;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return PushResult.Failed;
        }
    }

    public void Dispose()
    {
        key?.Dispose();
        http.Dispose();
    }
}

/// <summary>Subscriptions, settings and the schedule of notifications. Each kind at most once a day, claimed before it is sent.</summary>
public sealed class PushRepository(Database database, IPushSender sender, CheckinRepository checkins, TodayRepository today, CoachRepository coach, Life.Web.Settings.QuietStore quiet, Life.Web.Core.CoreRepository core, Life.Web.Together.TogetherBoard together, BerlinClock clock)
{
    private static DateTime Date(DateOnly day) => day.ToDateTime(TimeOnly.MinValue);

    public bool Available => sender.Available;

    public string? PublicKey => sender.PublicKey;

    /// <summary>Keeps a device. False when the form is wrong, the person has ten already or the endpoint belongs to someone else.</summary>
    public async Task<bool> SubscribeAsync(Guid userId, string? endpoint, string? p256dh, string? auth, CancellationToken cancellationToken = default)
    {
        if (PushRules.Check(endpoint, p256dh, auth) is not { } subscription)
        {
            return false;
        }

        try
        {
            return await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                """
                insert into push_subscriptions (user_id, endpoint, p256dh, auth)
                select @UserId, @Endpoint, @P256dh, @Auth where (select count(*) from push_subscriptions where user_id = @UserId) < @Max
                on conflict (endpoint) do update set p256dh = excluded.p256dh, auth = excluded.auth where push_subscriptions.user_id = excluded.user_id
                """,
                new { UserId = userId, subscription.Endpoint, subscription.P256dh, subscription.Auth, Max = PushRules.MaxSubscriptions }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.InsufficientPrivilege)
        {
            // The endpoint is another person's: row level security hides the row, so the conflict cannot be updated.
            return false;
        }
    }

    public async Task<bool> UnsubscribeAsync(Guid userId, string? endpoint, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "delete from push_subscriptions where endpoint = @Endpoint and user_id = @UserId", new { UserId = userId, Endpoint = endpoint ?? "" }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default)
        => database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "select count(*)::int from push_subscriptions where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken);

    public async Task<PushSettings> SettingsAsync(Guid userId, CancellationToken cancellationToken = default)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.QuerySingleOrDefaultAsync<PushSettings>(new CommandDefinition(
            """
            select morning as Morning, evening as Evening, warning as Warning, afternoon as Afternoon, week_start as WeekStart,
                   morning_at::int as MorningAt, evening_at::int as EveningAt, sport as Sport, sport_at::int as SportAt
            from push_settings where user_id = @UserId
            """,
            new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) ?? PushSettings.Default;

    public Task<int> SaveSettingsAsync(Guid userId, PushSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.MorningAt is < 0 or > 1439 || settings.EveningAt is < 0 or > 1439 || settings.SportAt is < 0 or > 1439
            ? Task.FromResult(0)
            : database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                """
                insert into push_settings (user_id, morning, evening, warning, afternoon, week_start, morning_at, evening_at, sport, sport_at)
                values (@UserId, @Morning, @Evening, @Warning, @Afternoon, @WeekStart, @MorningAt, @EveningAt, @Sport, @SportAt)
                on conflict (user_id) do update set morning = excluded.morning, evening = excluded.evening, warning = excluded.warning,
                  afternoon = excluded.afternoon, week_start = excluded.week_start, morning_at = excluded.morning_at, evening_at = excluded.evening_at,
                  sport = excluded.sport, sport_at = excluded.sport_at
                """,
                new { UserId = userId, settings.Morning, settings.Evening, settings.Warning, settings.Afternoon, settings.WeekStart, MorningAt = (short)settings.MorningAt, EveningAt = (short)settings.EveningAt, settings.Sport, SportAt = (short)settings.SportAt },
                transaction, cancellationToken: cancellationToken)), cancellationToken);
    }

    /// <summary>People with at least one device. Read in the sender's own narrow context.</summary>
    public async Task<IReadOnlyList<Guid>> UsersAsync(CancellationToken cancellationToken = default)
        => [.. await database.InContextAsync([(DbContextKey.Worker, "push")], (connection, transaction) => connection.QueryAsync<Guid>(new CommandDefinition(
            "select distinct user_id from push_subscriptions", transaction: transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)];

    /// <summary>One round for one person: what is due and not yet sent today goes out. A kind that reached no device stays open.</summary>
    public async Task<int> TickAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (!sender.Available)
        {
            return 0;
        }

        var settings = await SettingsAsync(userId, cancellationToken).ConfigureAwait(false);
        var now = clock.MinuteOfDay;
        var day = clock.Today;
        if (await quiet.IsOnAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            var facts = await core.FactsAsync(userId, cancellationToken).ConfigureAwait(false);
            var things = (await today.OpenAsync(userId, cancellationToken).ConfigureAwait(false)).Count;
            return await SendDueAsync(userId, day, await SentAsync(userId, day, cancellationToken).ConfigureAwait(false), PushRules.CorePlan(settings, day, now, facts, things, Life.Web.Together.TogetherRules.Morning(together.View())), cancellationToken).ConfigureAwait(false);
        }

        var state = await checkins.StateAsync(userId, cancellationToken).ConfigureAwait(false);
        var open = await today.OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var done = await today.DoneSinceAsync(userId, clock.DayStart, cancellationToken).ConfigureAwait(false);
        var sent = await SentAsync(userId, day, cancellationToken).ConfigureAwait(false);

        // Warnings cost a look at everything; only when one could still go out today.
        string? warning = null;
        if (settings.Warning && !sent.Contains("warning") && now >= settings.MorningAt + 5 && now <= PushRules.WarningUntil)
        {
            var warnings = (await coach.GroundAsync(userId, cancellationToken).ConfigureAwait(false)).Warnings;
            warning = warnings.Count > 0 ? warnings[0] : null;
        }

        return await SendDueAsync(userId, day, sent, PushRules.Plan(settings, now, day.DayOfWeek == DayOfWeek.Monday, state.MorningDone, state.EveningDone, state.WeekStarted, open.Count, done.Count, warning), cancellationToken).ConfigureAwait(false);
    }

    private async Task<HashSet<string>> SentAsync(Guid userId, DateOnly day, CancellationToken cancellationToken)
        => (await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<string>(new CommandDefinition(
            "select key from push_sent where user_id = @UserId and day = @Day", new { UserId = userId, Day = Date(day) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false)).ToHashSet();

    private async Task<int> SendDueAsync(Guid userId, DateOnly day, HashSet<string> sent, IReadOnlyList<(string Key, PushMessage Message)> plan, CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var (key, message) in plan)
        {
            if (sent.Contains(key) || !await ClaimAsync(userId, key, day, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            if (await SendAsync(userId, message, cancellationToken).ConfigureAwait(false) > 0)
            {
                count++;
            }
            else
            {
                await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
                    "delete from push_sent where user_id = @UserId and key = @Key and day = @Day", new { UserId = userId, Key = key, Day = Date(day) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
            }
        }

        return count;
    }

    private async Task<bool> ClaimAsync(Guid userId, string key, DateOnly day, CancellationToken cancellationToken)
        => await database.AsUserAsync(userId, (connection, transaction) => connection.ExecuteAsync(new CommandDefinition(
            "insert into push_sent (user_id, key, day) values (@UserId, @Key, @Day) on conflict do nothing", new { UserId = userId, Key = key, Day = Date(day) }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false) == 1;

    /// <summary>To every device of the person. A device the push service no longer knows is removed.</summary>
    public async Task<int> SendAsync(Guid userId, PushMessage message, CancellationToken cancellationToken = default)
    {
        var subscriptions = await database.AsUserAsync(userId, (connection, transaction) => connection.QueryAsync<PushSubscription>(new CommandDefinition(
            "select endpoint as Endpoint, p256dh as P256dh, auth as Auth from push_subscriptions where user_id = @UserId", new { UserId = userId }, transaction, cancellationToken: cancellationToken)), cancellationToken).ConfigureAwait(false);
        var sent = 0;
        foreach (var subscription in subscriptions)
        {
            switch (await sender.SendAsync(subscription, message, cancellationToken).ConfigureAwait(false))
            {
                case PushResult.Sent:
                    sent++;
                    break;
                case PushResult.Gone:
                    await UnsubscribeAsync(userId, subscription.Endpoint, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        return sent;
    }
}

/// <summary>Once a minute: every person with a device gets what is due. Off with Life:Push = off.</summary>
public sealed class PushService(PushRepository push, IConfiguration configuration, ILogger<PushService> logger) : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> LogFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(6, "PushFailed"), "Push round failed: {Kind}");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!push.Available || string.Equals(configuration["Life:Push"], "off", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            foreach (var userId in await SafeAsync(() => push.UsersAsync(stoppingToken), []).ConfigureAwait(false))
            {
                await SafeAsync(() => push.TickAsync(userId, stoppingToken), 0).ConfigureAwait(false);
            }
        }
    }

    private async Task<T> SafeAsync<T>(Func<Task<T>> work, T fallback)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // One failed person must not end the service. Only the kind of error is logged, never content.
        catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogFailure(logger, error.GetType().Name, null);
            return fallback;
        }
    }
}
