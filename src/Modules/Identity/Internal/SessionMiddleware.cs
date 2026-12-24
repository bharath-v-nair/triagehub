using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>The registered device for a device-only endpoint (sign-in, resume), set by the session middleware.</summary>
internal sealed class CurrentDevice
{
    public DeviceInfo? Info { get; set; }
}

/// <summary>
/// Device check, then session check, on every request (LLD §2): the device in a system-role transaction of its own
/// (no site scope exists yet), then the shift, the user, their roles and the idle time, then the site scope on the request
/// transaction. Nothing is cached, so a revoked device, a deactivated user or an ended role is refused on the next call.
/// Only a user-initiated call (<c>X-User-Activity: 1</c>) resets the idle timer; the sync worker's calls do not (ADR 0015 B5).
/// </summary>
internal static class SessionMiddleware
{
    private sealed record Outcome(string? Failure, DeviceInfo? Device, Guid SessionId, StaffInfo? Staff, IReadOnlyList<RoleInfo> Roles, DateTimeOffset ShiftExpiresAt, IReadOnlyList<string>? Tools = null);

    public static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var access = Access.Of(context.GetEndpoint());
        if (access is EndpointAccess.None or EndpointAccess.Anonymous)
        {
            await next(context);
            return;
        }

        var services = context.RequestServices;
        var rules = services.GetRequiredService<SessionRules>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var cancel = context.RequestAborted;
        var credential = context.Request.Cookies[SessionRules.DeviceCookie];
        var token = access is EndpointAccess.Session or EndpointAccess.SessionOrDisplay ? context.Request.Cookies[SessionRules.SessionCookie] : null;
        var userActivity = context.Request.Headers["X-User-Activity"] == "1";
        var report = SyncReport.Read(context.Request.Headers);

        var bearer = access == EndpointAccess.ToolToken ? Bearer(context.Request) : null;
        if (access == EndpointAccess.ToolToken && context.Request.Headers.ContainsKey("Origin"))
        {
            // An AI client is a program, not a web page: a page that reaches this address is refused, whatever it holds.
            await Problems.WriteAsync(context, StatusCodes.Status403Forbidden, "forbidden", "Not for web pages");
            return;
        }

        var outcome = access == EndpointAccess.ToolToken
            ? bearer is null
                ? new Outcome("token_required", null, default, null, [], default)
                : await services.GetRequiredService<SystemWork>().RunAsync((_, tx) => ResolveToolAsync(tx, bearer, rules, now, cancel), null, cancel)
            : string.IsNullOrEmpty(credential)
                ? new Outcome("device_required", null, default, null, [], default)
                : await services.GetRequiredService<SystemWork>().RunAsync(
                    (_, tx) => ResolveAsync(tx, Secrets.Hash(credential), string.IsNullOrEmpty(token) ? null : Secrets.Hash(token), access, userActivity, report, rules, now, cancel), null, cancel);

        if (outcome.Failure is { } failure)
        {
            await Problems.WriteAsync(context, StatusCodes.Status401Unauthorized, failure, failure switch
            {
                "session_idle" => "Idle for too long: resume with your PIN",
                "session_expired" => "The shift has ended: sign in again",
                "device_revoked" => "This device is no longer registered",
                "device_required" => "This device is not registered",
                "token_required" => "This token is unknown or over: make a new one in TriageHub",
                _ => "Sign in first",
            }, failure == "device_revoked" ? null : outcome.Device?.Kind);
            return;
        }

        var device = outcome.Device!;
        var actor = services.GetRequiredService<RequestActor>();
        if (outcome.Staff is null && access == EndpointAccess.SessionOrDisplay)
        {
            // A paired display: read-only, its own site, no staff session (ADR 0009); the endpoint decides what it may see.
            actor.SetDevice(device.Id);
            var display = services.GetRequiredService<RequestSession>();
            display.SetDisplay(device.Id, device.SiteId, device.Kind);
            context.User = display.ToPrincipal();
            var displayLimits = services.GetRequiredService<RateLimits>();
            if (!displayLimits.TryAcquire($"device:{device.Id}:r", displayLimits.ReadsPerMinute, out var wait))
            {
                await RateLimits.RefuseAsync(context, wait);
                return;
            }

            var displayTransaction = services.GetRequiredService<RequestTransaction>();
            if (displayTransaction.IsActive)
            {
                await displayTransaction.ApplyScopeAsync(SiteScope.Site(device.SiteId), cancel);
            }

            await next(context);
            return;
        }

        if (access == EndpointAccess.SiteDevice)
        {
            // A registered device before anyone signs in (sign-in's ED pulse): read-only, its own site; the endpoint decides
            // which kinds of device get an answer.
            actor.SetDevice(device.Id);
            services.GetRequiredService<RequestSession>().SetDevice(device.Id, device.SiteId, device.Kind);
            var deviceLimits = services.GetRequiredService<RateLimits>();
            if (!deviceLimits.TryAcquire($"device:{device.Id}:r", deviceLimits.ReadsPerMinute, out var deviceWait))
            {
                await RateLimits.RefuseAsync(context, deviceWait);
                return;
            }

            var deviceTransaction = services.GetRequiredService<RequestTransaction>();
            if (deviceTransaction.IsActive)
            {
                await deviceTransaction.ApplyScopeAsync(SiteScope.Site(device.SiteId), cancel);
            }

            await next(context);
            return;
        }

        if (access == EndpointAccess.DeviceOnly)
        {
            services.GetRequiredService<CurrentDevice>().Info = device;
            actor.SetDevice(device.Id);
            await next(context);
            return;
        }

        var staff = outcome.Staff!;
        var central = outcome.Roles.Any(r => r.SiteId is null);
        var roles = outcome.Roles.Select(r => r.Role).Distinct().ToList();
        var limits = services.GetRequiredService<RateLimits>();
        var write = Access.IsWrite(context);
        var limit = write ? limits.WritesPerMinute : limits.ReadsPerMinute;
        var kind = write ? "w" : "r";
        if (access == EndpointAccess.ToolToken)
        {
            // A limit of its own: a client that loops must not use up the reads of the person's tablet.
            if (!limits.TryAcquire($"tool:{outcome.SessionId}", ToolCallsPerMinute, out var toolWait))
            {
                await RateLimits.RefuseAsync(context, toolWait);
                return;
            }
        }
        else if (!limits.TryAcquire($"device:{device.Id}:{kind}", limit, out var retry) || !limits.TryAcquire($"staff:{staff.Id}:{kind}", limit, out retry))
        {
            await RateLimits.RefuseAsync(context, retry);
            return;
        }

        actor.Set(staff.Id, roles[0], device.Id);
        var session = services.GetRequiredService<RequestSession>();
        session.Set(outcome.SessionId, staff.Id, staff.DisplayName, roles, central, device.Id, device.Kind, device.SiteId, outcome.ShiftExpiresAt,
            outcome.Roles.Any(r => r.SiteId is null && r.Role == "Admin"), device.CareAreas);
        session.Tools = outcome.Tools ?? [];
        context.User = session.ToPrincipal();
        var transaction = services.GetRequiredService<RequestTransaction>();
        if (transaction.IsActive)
        {
            await transaction.ApplyScopeAsync(central ? SiteScope.AllSites : SiteScope.Site(device.SiteId), cancel);
        }

        await next(context);
    }

    internal const int ToolCallsPerMinute = 60;

    private static string? Bearer(HttpRequest request) =>
        request.Headers.Authorization.ToString() is var header && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && header[7..].Trim() is { Length: > 0 } token ? token : null;

    // The same checks as every request of the person: device, session, idle time, shift and roles. The token adds nothing.
    private static async Task<Outcome> ResolveToolAsync(RequestTransaction tx, string token, SessionRules rules, DateTimeOffset now, CancellationToken cancel) =>
        await ToolTokens.FindAsync(tx, token, now, cancel) is { } found
            ? await ResolveAsync(tx, found.Device, found.Session, EndpointAccess.ToolToken, false, null, rules, now, cancel) with { Tools = found.Tools }
            : new Outcome("token_required", null, default, null, [], default);

    private static async Task<Outcome> ResolveAsync(
        RequestTransaction tx, string credentialHash, string? tokenHash, EndpointAccess access, bool userActivity, SyncReport? report, SessionRules rules, DateTimeOffset now, CancellationToken cancel)
    {
        var device = await Lookups.FindDeviceAsync(tx, credentialHash, cancel);
        if (device is null)
        {
            return new Outcome("device_required", null, default, null, [], default);
        }

        if (device.Revoked)
        {
            return new Outcome("device_revoked", device, default, null, [], default);
        }

        // Before any session check, so a tablet whose shift has idled out still reports what it holds (B6).
        await SyncReport.SaveAsync(tx, device.Id, report, now, cancel);

        if (access is EndpointAccess.DeviceOnly or EndpointAccess.SiteDevice || (access == EndpointAccess.SessionOrDisplay && DeviceKinds.IsScreen(device.Kind)))
        {
            return new Outcome(null, device, default, null, [], default);
        }

        if (tokenHash is null)
        {
            return new Outcome("session_required", device, default, null, [], default);
        }

        (Guid Id, Guid StaffId, DateTimeOffset Expires, DateTimeOffset LastActivity)? session = null;
        await using (var command = tx.CreateCommand(
            "select id, staff_id, expires_at, last_activity_at from identity.device_session where token_hash = $1 and device_id = $2 and ended_at is null",
            tokenHash, device.Id))
        {
            await using var reader = await command.ExecuteReaderAsync(cancel);
            if (await reader.ReadAsync(cancel))
            {
                session = (reader.GetGuid(0), reader.GetGuid(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3));
            }
        }

        if (session is not { } found)
        {
            return new Outcome("session_required", device, default, null, [], default);
        }

        var staff = await Lookups.FindStaffByIdAsync(tx, found.StaffId, now, cancel);
        var roles = staff?.EligibleOn(device) ?? [];
        if (staff is not { IsActive: true } || roles.Count == 0)
        {
            return new Outcome("session_required", device, default, null, [], default);
        }

        if (now >= found.Expires)
        {
            return new Outcome("session_expired", device, found.Id, staff, roles, found.Expires);
        }

        if (now - found.LastActivity > rules.ServerIdle)
        {
            return new Outcome("session_idle", device, found.Id, staff, roles, found.Expires);
        }

        if (userActivity)
        {
            await using var touch = tx.CreateCommand("update identity.device_session set last_activity_at = $1 where id = $2", now, found.Id);
            await touch.ExecuteNonQueryAsync(cancel);
        }

        return new Outcome(null, device, found.Id, staff, roles, found.Expires);
    }
}
