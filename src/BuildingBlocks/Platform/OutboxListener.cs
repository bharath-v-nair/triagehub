using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// "There may be new outbox rows" between the listener and the dispatcher loop. It holds one wake-up: several commits during
/// a batch cause one more batch, and a commit that lands while the batch runs is never forgotten.
/// </summary>
internal sealed class OutboxWake
{
    private readonly Channel<bool> _pending =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Set() => _pending.Writer.TryWrite(true);

    /// <summary>Returns at the next wake-up (at once if one is pending), or after <paramref name="longest"/>.</summary>
    public async Task WaitAsync(TimeSpan longest, TimeProvider time, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(longest, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        try
        {
            await _pending.Reader.ReadAsync(either.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The poll interval passed with no wake-up.
        }
    }
}

/// <summary>
/// Hears <see cref="Outbox.WakeChannel"/> and wakes this instance's dispatcher, so a change does not wait for the poll (N8).
/// Every instance listens, because only the lease holder can dispatch and a commit may come from any of them. NOTIFY only makes
/// it faster: it is not kept for a listener that is away, so the poll stays, and each new connection starts with one wake-up.
/// <para>
/// The connection is a session that stays open, one per instance from the system pool. A quiet connection is checked every
/// 30 seconds, so one that died silently is replaced.
/// </para>
/// </summary>
internal sealed class OutboxListener(DatabaseConnections connections, OutboxWake wake, ILogger<OutboxListener> logger) : BackgroundService
{
    private static readonly TimeSpan CheckAfterQuiet = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Outbox listener lost its connection ({ExceptionType}); the poll carries on, listening again in {Seconds} s",
                    exception.GetType().Name, ReconnectDelay.TotalSeconds);
                await Task.Delay(ReconnectDelay, stoppingToken);
            }
        }
    }

    private async Task ListenAsync(CancellationToken stoppingToken)
    {
        await using var connection = await connections.System.OpenConnectionAsync(stoppingToken);
        connection.Notification += (_, _) => wake.Set();
        await using (var listen = new NpgsqlCommand($"listen {Outbox.WakeChannel}", connection))
        {
            await listen.ExecuteNonQueryAsync(stoppingToken);
        }

        wake.Set(); // for commits made before this connection listened
        while (true)
        {
            if (!await connection.WaitAsync(CheckAfterQuiet, stoppingToken))
            {
                await using var check = new NpgsqlCommand("select 1", connection);
                await check.ExecuteNonQueryAsync(stoppingToken);
            }
        }
    }
}
