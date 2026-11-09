using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Ops.Internal;

/// <summary>Live updates as the ops view sees them: the oldest event the dispatcher has not sent yet, and dead letters.</summary>
internal sealed record LiveUpdatesHealth(string Status, int? OldestPendingSeconds, int DeadLetters);

/// <summary>Reads the platform outbox as the system role (the app role may only insert into it); no patient data.</summary>
internal sealed class PlatformProbe(DatabaseConnections connections)
{
    /// <summary>Over 10 s behind: lagging (N8 is about 2 s); over 60 s: stopped.</summary>
    public async Task<LiveUpdatesHealth> LiveUpdatesAsync(DateTimeOffset now, CancellationToken cancel)
    {
        try
        {
            await using var command = connections.System.CreateCommand("""
                select min(occurred_at) filter (where dead_lettered_at is null),
                       count(*) filter (where dead_lettered_at is not null)::int
                  from platform.outbox where dispatched_at is null
                """);
            await using var reader = await command.ExecuteReaderAsync(cancel);
            await reader.ReadAsync(cancel);
            var oldest = reader.IsDBNull(0) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(0);
            var dead = reader.GetInt32(1);
            var seconds = DeviceHealth.Seconds(oldest, now);
            return new(seconds switch { > 60 => "stopped", > 10 => "lagging", _ => "ok" }, seconds, dead);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new("unknown", null, 0);
        }
    }
}
