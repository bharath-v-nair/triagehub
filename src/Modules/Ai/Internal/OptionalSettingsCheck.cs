using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>
/// Says once at start which optional features are off because a setting is missing. The settings are named, never their
/// values. Everything else starts: triage must not depend on an assistant.
/// </summary>
internal sealed partial class OptionalSettingsCheck(DatabaseConnections connections, AiOptions options, ILogger<OptionalSettingsCheck> log) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!connections.HasPilot)
        {
            FeatureOff(log, "Pilot data (data assistant and weekly report) and research data", "ConnectionStrings__Analyst");
        }
        else if (!connections.HasAnalyst)
        {
            FeatureOff(log, "Research data", "ConnectionStrings__Analyst");
        }

        if (options.KeyMissing)
        {
            FeatureOff(log, "All AI features (voice vitals, protocol assistant, data questions)", "Ai__ApiKey");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 7120, Level = LogLevel.Warning, Message = "Feature off: {Feature}. The optional setting {Setting} is not set. Everything else runs.")]
    private static partial void FeatureOff(ILogger log, string feature, string setting);
}
