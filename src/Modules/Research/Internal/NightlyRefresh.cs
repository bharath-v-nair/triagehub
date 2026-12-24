using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TriageHub.Modules.Research.Internal;

/// <summary>
/// Refreshes the reporting copy once a night, at 02:00 IST (<c>ResearchCopy:Enabled=false</c> stops it). It looks every five
/// minutes for a missed run, so a server that slept through the night catches up when it wakes.
/// </summary>
internal sealed class NightlyRefresh(ReportingCopy copy, TimeProvider time, ILogger<NightlyRefresh> logger) : BackgroundService
{
    private static readonly TimeSpan Ist = new(5, 30, 0);
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    /// <summary>Due when the last refresh finished before the latest 02:00 IST, or there was none.</summary>
    public static bool IsDue(DateTimeOffset? lastFinished, DateTimeOffset now)
    {
        var local = now.ToOffset(Ist);
        var latest = new DateTimeOffset(local.Date.AddHours(2), Ist);
        latest = latest > now ? latest.AddDays(-1) : latest;
        return lastFinished is not { } finished || finished < latest;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            do
            {
                try
                {
                    if (IsDue((await copy.LastAsync(stoppingToken))?.FinishedAt, time.GetUtcNow()))
                    {
                        var run = await copy.RefreshAsync("nightly", null, stoppingToken);
                        logger.LogInformation("Reporting copy refreshed: {Rows} rows", run.Rows);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // The old copy stays; the next look tries again. Type only: a database message can quote a value.
                    logger.LogError("Reporting copy refresh failed: {ExceptionType}", e.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}
