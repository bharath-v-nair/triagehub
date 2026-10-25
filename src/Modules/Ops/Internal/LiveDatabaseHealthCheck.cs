using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace TriageHub.Modules.Ops.Internal;

internal sealed partial class LiveDatabaseHealthCheck(LiveDatabaseProbe probe, ILogger<LiveDatabaseHealthCheck> logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!probe.IsConfigured)
        {
            return HealthCheckResult.Unhealthy("Live database not configured.");
        }

        try
        {
            await probe.PingAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogUnreachable(logger, exception.GetType().Name);
            return HealthCheckResult.Unhealthy("Live database unreachable.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live database unreachable ({ExceptionType})")]
    private static partial void LogUnreachable(ILogger logger, string exceptionType);
}
