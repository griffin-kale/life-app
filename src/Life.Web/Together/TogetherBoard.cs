using Life.Web.Calendar;
using Life.Web.Security;

namespace Life.Web.Together;

/// <summary>
/// Keeps the last good answer of both sources in memory, so the start page never waits for the network. Nothing is stored:
/// after a restart the first round fills it again. An answer that got too old counts as missing, so the page never shows
/// yesterday's state as if it were today's.
/// </summary>
public sealed class TogetherBoard(ITogetherSources sources, BerlinClock clock, ILogger<TogetherBoard> logger)
{
    public static readonly TimeSpan CalendarEvery = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan WeatherEvery = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan CalendarKeeps = TimeSpan.FromHours(3);
    public static readonly TimeSpan WeatherKeeps = TimeSpan.FromHours(6);

    private static readonly Action<ILogger, string, string, Exception?> LogFailure =
        LoggerMessage.Define<string, string>(LogLevel.Warning, new EventId(7, "TogetherFailed"), "Shared {Source} not readable: {Kind}");

    private volatile Kept<Occurrence>? calendar;
    private volatile Kept<WeatherHour>? weather;
    private DateTimeOffset calendarNext = DateTimeOffset.MinValue;
    private DateTimeOffset weatherNext = DateTimeOffset.MinValue;

    private sealed record Kept<T>(DateTimeOffset At, IReadOnlyList<T> Rows);

    /// <summary>False when neither source is set up. Then Life has no page "Wir".</summary>
    public bool Available => sources.HasCalendar || sources.HasWeather;

    public TogetherView? View()
    {
        if (!Available)
        {
            return null;
        }

        var now = clock.UtcNow;
        var day = TogetherRules.ShownDay(now);
        var dates = calendar is { } c && now - c.At <= CalendarKeeps ? c.Rows : null;
        var look = weather is { } w && now - w.At <= WeatherKeeps ? WeatherRules.Look(w.Rows, day, now) : null;
        return new TogetherView(day != clock.Today, look, sources.HasWeather && look is null,
            dates is null ? null : TogetherRules.Day(dates, day, now), sources.HasCalendar && dates is null, dates is null ? [] : TogetherRules.Soon(dates, day));
    }

    /// <summary>Asks each source that is due. One that fails keeps its last answer and is asked again soon. Only the service calls this.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        if (sources.HasCalendar && now >= calendarNext)
        {
            var from = BerlinTime.At(clock.Today, 0).AddDays(-1);
            calendar = await TryAsync("calendar", async () => ICalendar.Parse(await sources.CalendarAsync(cancellationToken).ConfigureAwait(false), from, from.AddDays(TogetherRules.SoonDays + 4)), now, cancellationToken).ConfigureAwait(false) ?? calendar;
            calendarNext = now + (calendar?.At == now ? CalendarEvery : RetryAfter);
        }

        if (sources.HasWeather && now >= weatherNext)
        {
            weather = await TryAsync("weather", async () => WeatherRules.Parse(await sources.WeatherAsync(clock.Today, cancellationToken).ConfigureAwait(false)), now, cancellationToken).ConfigureAwait(false) ?? weather;
            weatherNext = now + (weather?.At == now ? WeatherEvery : RetryAfter);
        }
    }

    private async Task<Kept<T>?> TryAsync<T>(string source, Func<Task<IReadOnlyList<T>>> read, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            return new Kept<T>(now, await read().ConfigureAwait(false));
        }
#pragma warning disable CA1031 // Foreign input: whatever is wrong with it, the page says "not readable" and the round goes on.
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogFailure(logger, source, error.GetType().Name, null);
            return null;
        }
    }
}

/// <summary>Looks once a minute whether a source is due. `Life:Together=off` stops it.</summary>
public sealed class TogetherService(TogetherBoard board, IConfiguration configuration) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!board.Available || string.Equals(configuration["Life:Together"], "off", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            await board.RefreshAsync(stoppingToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
