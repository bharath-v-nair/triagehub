using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Api;

/// <summary>
/// The live-updates hub at <c>/api/v1/hubs/live</c> (ADR 0010, ADR 0015 S25). It is mapped outside the transactional
/// <c>/api/v1</c> group on purpose: a connection lasts hours, so it must not hold a pooled database connection or an open
/// transaction. The session middleware checks the device and the shift (and the XSRF header on negotiate) when the
/// connection starts, and <see cref="LiveConnectionWatcher"/> re-checks open connections. Catch-up reads go through
/// <c>GET /changes</c>; pushes come from the dispatcher after commit (a later step).
/// </summary>
public sealed class LiveHub(LiveConnections connections) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var session = Context.GetHttpContext()!.RequestServices.GetRequiredService<RequestSession>();
        connections.Add(Context, session.SessionId!.Value);
        if (session is { IsCentral: false, SiteId: { } siteId })
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"site:{siteId}");
        }

        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Open hub connections and the shift session each belongs to.</summary>
public sealed class LiveConnections
{
    private readonly ConcurrentDictionary<string, (HubCallerContext Context, Guid SessionId)> _open = new();

    public int Count => _open.Count;

    public void Add(HubCallerContext context, Guid sessionId) => _open[context.ConnectionId] = (context, sessionId);

    public void Remove(string connectionId) => _open.TryRemove(connectionId, out _);

    public IReadOnlyList<(HubCallerContext Context, Guid SessionId)> Snapshot() => [.. _open.Values];
}

/// <summary>
/// Closes hub connections whose session is no longer valid: signed out, device revoked, user deactivated, role ended,
/// shift over, or idle over 15 minutes (a connection does not count as user activity). Runs every
/// <c>Hub:RevalidateSeconds</c> (default 10), so access ends within that time rather than at the next reconnect.
/// </summary>
public sealed class LiveConnectionWatcher(LiveConnections connections, ISessionValidator validator, IConfiguration configuration, ILogger<LiveConnectionWatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(configuration.GetValue("Hub:RevalidateSeconds", 10)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await CheckOnceAsync(stoppingToken);
        }
    }

    public async Task CheckOnceAsync(CancellationToken cancellationToken)
    {
        foreach (var group in connections.Snapshot().GroupBy(c => c.SessionId))
        {
            try
            {
                if (await validator.IsStillValidAsync(group.Key, cancellationToken))
                {
                    continue;
                }

                foreach (var (context, _) in group)
                {
                    context.Abort();
                    connections.Remove(context.ConnectionId);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("Hub session re-check failed: {ExceptionType}", exception.GetType().Name); // retried at the next tick
            }
        }
    }
}
