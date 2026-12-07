namespace Life.Web.Coach;

/// <summary>Writes the sentence of the day in the background after a check-in. Off with Life:Coach = off.</summary>
public sealed class CoachWriterService(CoachRepository coach, IConfiguration configuration, ILogger<CoachWriterService> logger) : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> LogFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(5, "CoachFailed"), "Coach round failed: {Kind}");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.Equals(configuration["Life:Coach"], "off", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                foreach (var (userId, day, kind) in await coach.WaitingAsync(stoppingToken).ConfigureAwait(false))
                {
                    await coach.WriteDayAsync(userId, DateOnly.FromDateTime(day), kind, stoppingToken).ConfigureAwait(false);
                }
            }
#pragma warning disable CA1031 // One failed round must not end the service. Only the kind of error is logged, never content.
            catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogFailure(logger, error.GetType().Name, null);
            }
        }
    }
}
