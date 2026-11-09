using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Api;

/// <summary>
/// The live-updates hub at <c>/api/v1/hubs/live</c> (ADR 0010, ADR 0015 S25). It is mapped outside the transactional
/// <c>/api/v1</c> group on purpose: a connection lasts hours, so it must not hold a pooled database connection or an open
/// transaction. The session middleware checks the device and the shift, or the paired display's credential (and the XSRF
/// header on negotiate) when the connection starts, and <see cref="LiveConnectionWatcher"/> re-checks open connections.
/// <para>
/// Groups come only from those claims; the hub has no method a client can call, so no client picks a group. Site staff join
/// <c>site:{id}:board</c>, a display joins <c>site:{id}:display</c> and nothing else. Central roles join no group yet (the
/// overview screen is a later step). Catch-up reads go through <c>GET /changes</c> and <c>GET /display/changes</c>.
/// </para>
/// </summary>
public sealed class LiveHub(LiveConnections connections, ISessionValidator validator) : Hub
{
    public static string BoardGroup(Guid siteId) => $"site:{siteId}:board";

    public static string DisplayGroup(Guid siteId) => $"site:{siteId}:display";

    /// <summary>Staff wall boards (ADR 0019 §10): a version-only nudge per change, never the change itself; the screen reloads its projection.</summary>
    public static string WallGroup(Guid siteId) => $"site:{siteId}:wall";

    public override async Task OnConnectedAsync()
    {
        var user = Context.User!;
        Guid? Claim(string type) => user.FindFirst(type)?.Value is { } value ? Guid.Parse(value) : null;
        var siteId = Claim(LiveClaims.SiteId)!.Value;
        connections.Add(Context, Claim(LiveClaims.SessionId), Claim(LiveClaims.DeviceId)!.Value);
        // Checked again once registered: a sign-out or revoke between the request check and Add would otherwise be missed until the watcher's next tick.
        var stillValid = Claim(LiveClaims.SessionId) is { } sessionId
            ? await validator.IsStillValidAsync(sessionId, Context.ConnectionAborted)
            : await validator.IsDisplayStillValidAsync(Claim(LiveClaims.DeviceId)!.Value, Context.ConnectionAborted);
        if (!stillValid)
        {
            connections.Remove(Context.ConnectionId);
            Context.Abort();
            return;
        }

        var group = user.FindFirst(LiveClaims.Audience)?.Value switch
        {
            LiveClaims.DisplayAudience => DisplayGroup(siteId),
            LiveClaims.WallAudience => WallGroup(siteId),
            LiveClaims.BoardAudience => BoardGroup(siteId),
            _ => null,
        };
        if (group is not null)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, group);
        }

        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// Open hub connections with the shift session (none for a display) and device each belongs to (review S5), so sign-out
/// and revocation close them at once.
/// </summary>
public sealed class LiveConnections : ILiveConnectionCloser, ILiveConnectionCount
{
    private readonly ConcurrentDictionary<string, LiveConnection> _open = new();

    public int Count => _open.Count;

    public void Add(HubCallerContext context, Guid? sessionId, Guid deviceId) => _open[context.ConnectionId] = new(context, sessionId, deviceId);

    public void Remove(string connectionId) => _open.TryRemove(connectionId, out _);

    public IReadOnlyList<LiveConnection> Snapshot() => [.. _open.Values];

    public void CloseSession(Guid sessionId) => Close(c => c.SessionId == sessionId);

    public void CloseDevice(Guid deviceId) => Close(c => c.DeviceId == deviceId);

    public void Close(Func<LiveConnection, bool> which)
    {
        foreach (var connection in _open.Values.Where(which))
        {
            connection.Context.Abort();
            Remove(connection.Context.ConnectionId);
        }
    }
}

public sealed record LiveConnection(HubCallerContext Context, Guid? SessionId, Guid DeviceId);

/// <summary>
/// Closes hub connections that are no longer allowed: for staff, the session signed out, device revoked, user deactivated,
/// role ended, shift over, or idle over 15 minutes (a connection does not count as user activity); for a display, the
/// device revoked. Runs every <c>Hub:RevalidateSeconds</c> (default 10), so access ends within that time even when the
/// change was made outside the API; sign-out and the revoke endpoint close connections at once.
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
        foreach (var group in connections.Snapshot().GroupBy(c => (c.SessionId, c.DeviceId)))
        {
            try
            {
                var (sessionId, deviceId) = group.Key;
                var valid = sessionId is { } id
                    ? await validator.IsStillValidAsync(id, cancellationToken)
                    : await validator.IsDisplayStillValidAsync(deviceId, cancellationToken);
                if (!valid)
                {
                    connections.Close(group.Contains);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("Hub connection re-check failed: {ExceptionType}", exception.GetType().Name); // retried at the next tick
            }
        }
    }
}

/// <summary>
/// Sends committed feed rows to the hub groups of their site (called by the outbox dispatcher after commit): staff changes
/// as <c>change</c> to the board group, display changes as <c>displayChanged</c> to the display group, each in its own typed shape.
/// Wall boards get one <c>wallChanged</c> with the latest version per site and batch: no payload, so nothing staff-only reaches the TV.
/// </summary>
public sealed class LiveChangePublisher(IHubContext<LiveHub> hub) : IChangePublisher
{
    public async Task PublishAsync(IReadOnlyList<FeedChange> changes, CancellationToken cancellationToken)
    {
        foreach (var change in changes)
        {
            if (Changes.IsDisplay(change.Type))
            {
                await hub.Clients.Group(LiveHub.DisplayGroup(change.SiteId)).SendAsync("displayChanged", Changes.ToDisplay(change.Version, change.Payload), cancellationToken);
            }
            else
            {
                await hub.Clients.Group(LiveHub.BoardGroup(change.SiteId)).SendAsync(
                    "change", Changes.ToStaff(change.Version, change.Type, change.Entity, change.EntityId, change.Payload), cancellationToken);
            }
        }

        foreach (var site in changes.GroupBy(c => c.SiteId))
        {
            await hub.Clients.Group(LiveHub.WallGroup(site.Key)).SendAsync("wallChanged", new { version = site.Max(c => c.Version) }, cancellationToken);
        }
    }
}
