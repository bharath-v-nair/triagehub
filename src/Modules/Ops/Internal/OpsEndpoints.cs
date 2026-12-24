using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Audit.Contracts;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Triage.Contracts;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Ops.Internal;

/// <summary>
/// S7 live ops (LLD §6): <c>GET /ops/summary</c> (health, load, latency, errors, unsent commands, the N33 alerts) and
/// <c>GET /ops/devices</c>. For the system admin; a hospital manager (or a site admin) sees the same screen with only their
/// own site's devices and alerts, through the request's site scope. Device labels, kinds and counts only: no patient data.
/// </summary>
internal static class OpsEndpoints
{
    private static readonly string[] Readers = ["Admin", "HospitalManager"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/ops/summary", SummaryAsync);
        api.MapGet("/ops/devices", DevicesAsync);
    }

    private static async Task<IResult> DevicesAsync(RequestSession session, IDeviceStatusReader devices, ISiteDirectory sites, TimeProvider time, CancellationToken cancel)
    {
        if (Refuse(session) is { } refused)
        {
            return refused;
        }

        var now = time.GetUtcNow();
        var codes = await CodesAsync(sites, cancel);
        var list = await devices.ListAsync(cancel);
        return TypedResults.Ok(list
            .Select(d => (Device: d, Status: DeviceHealth.Status(d, now)))
            .OrderBy(d => DeviceHealth.Rank(d.Status)).ThenBy(d => codes.GetValueOrDefault(d.Device.SiteId)).ThenBy(d => d.Device.Label)
            .Select(d => new
            {
                deviceId = d.Device.Id,
                siteCode = codes.GetValueOrDefault(d.Device.SiteId, "?"),
                label = d.Device.Label,
                kind = d.Device.Kind,
                lastSeenAt = d.Device.LastSeenAt,
                backlog = d.Device.Backlog,
                oldestUnsentAt = d.Device.Backlog > 0 ? d.Device.OldestUnsentAt : null,
                storagePersisted = d.Device.StoragePersisted,
                status = d.Status,
            }));
    }

    private static async Task<IResult> SummaryAsync(
        RequestSession session, IDeviceStatusReader devices, ISiteDirectory sites, ITriageCounts triages, RequestStats stats,
        PlatformProbe platform, LiveDatabaseProbe database, ILiveConnectionCount? live, TimeProvider time, IAuditChain audit, CancellationToken cancel)
    {
        if (Refuse(session) is { } refused)
        {
            return refused;
        }

        var now = time.GetUtcNow();
        var codes = await CodesAsync(sites, cancel);
        var list = await devices.ListAsync(cancel);
        var unsent = list.Where(d => d.Backlog > 0).ToList();
        var minutes = stats.LastHour();
        var last15 = minutes.TakeLast(15).ToList();
        var requests15 = last15.Sum(m => m.Requests);
        var errors15 = last15.Sum(m => m.Errors);
        var alerts = unsent
            .Where(d => DeviceHealth.Status(d, now) == DeviceHealth.Alert)
            .OrderBy(d => d.OldestUnsentAt)
            .Select(d => new
            {
                kind = "device_backlog",
                deviceId = d.Id,
                siteCode = codes.GetValueOrDefault(d.SiteId, "?"),
                label = d.Label,
                deviceKind = d.Kind,
                backlog = d.Backlog,
                oldestUnsentSeconds = DeviceHealth.Seconds(d.OldestUnsentAt ?? d.LastSeenAt, now),
                notSeenSeconds = DeviceHealth.Seconds(d.LastSeenAt, now),
            })
            .ToList();

        return TypedResults.Ok(new
        {
            generatedAt = now,
            scope = session.IsCentral ? "all_sites" : "site",
            health = new { database = await PingAsync(database, cancel), liveUpdates = await platform.LiveUpdatesAsync(now, cancel), auditLog = await AuditAsync(audit, cancel) },
            // The last full minute, so the figure does not dip at the start of each minute.
            requestsPerSecond = Math.Round(minutes[^2].Requests / 60.0, 2),
            readP95Ms = stats.P95(5, write: false),
            writeP95Ms = stats.P95(5, write: true),
            requests15m = requests15,
            errors15m = errors15,
            errorRate = requests15 == 0 ? 0 : Math.Round(errors15 / (double)requests15, 4),
            signalrConnections = live?.Count ?? 0,
            unsentCommands = unsent.Sum(d => d.Backlog ?? 0),
            devicesWithUnsent = unsent.Count,
            oldestUnsyncedSeconds = unsent.Select(d => DeviceHealth.Seconds(d.OldestUnsentAt, now)).Max(),
            rulesMismatches24h = await triages.RuleMismatchesSinceAsync(now.AddHours(-24), cancel),
            alerts,
            minutes = minutes.Select(m => new { at = m.At, requests = m.Requests, errors = m.Errors, readP95Ms = m.ReadP95Ms, writeP95Ms = m.WriteP95Ms }),
            // A site role sees its own site's counts only; the latency and error figures above are system-wide.
            requestsBySite = codes.Where(c => session.IsCentral || c.Key == session.SiteId).Select(c => new
            {
                siteCode = c.Value,
                lastMinute = minutes[^2].BySite.GetValueOrDefault(c.Key),
                last15m = last15.Sum(m => m.BySite.GetValueOrDefault(c.Key)),
            }).OrderBy(s => s.siteCode),
        });
    }

    private static async Task<string> PingAsync(LiveDatabaseProbe database, CancellationToken cancel)
    {
        try
        {
            await database.PingAsync(cancel);
            return "ok";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return "down";
        }
    }

    private static async Task<AuditChainStatus> AuditAsync(IAuditChain audit, CancellationToken cancel)
    {
        try
        {
            return await audit.StatusAsync(cancel);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new("unknown", null);
        }
    }

    private static async Task<Dictionary<Guid, string>> CodesAsync(ISiteDirectory sites, CancellationToken cancel) =>
        (await sites.ListAsync(cancel)).ToDictionary(s => s.Id, s => s.Code);

    // A central session reads every hospital, so a role that the person has at one hospital gives nothing there.
    private static IResult? Refuse(RequestSession session) => (session.IsCentral ? session.IsCentralAdmin : Readers.Any(session.InRole))
        ? null
        : Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "System admin and hospital manager only");
}
