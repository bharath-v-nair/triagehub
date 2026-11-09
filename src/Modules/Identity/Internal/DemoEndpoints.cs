using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Identity.Internal;

internal sealed record DemoSignInRequest(string? Role);

/// <summary>
/// The demo role switcher ("try as nurse / doctor / …", no password; ADR 0009). Mapped only when <c>Demo:Mode</c> is true,
/// so in any other configuration the route does not exist. A test fails the build if a shipped configuration turns it on.
/// </summary>
internal static class DemoEndpoints
{
    private static readonly string[] Roles =
        ["DEO", "Nurse", "Doctor", "HospitalManager", "PI", "Coordinator", "ClinicalArchitect", "Biostatistician", "Analyst", "FieldCoordinator", "Admin"];

    public static void Map(IEndpointRouteBuilder api) => api.MapPost("/demo/session", SignInAsync).DeviceOnly().LimitByIp().AllowWithoutIdempotencyKey();

    private static async Task<IResult> SignInAsync(
        DemoSignInRequest body, CurrentDevice currentDevice, RequestTransaction tx, RequestActor actor, SystemWork work, SessionRules rules,
        TimeProvider time, IdentityDbContext db, AuditWriter audit, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        var device = currentDevice.Info!;
        if (body.Role is null || !Roles.Contains(body.Role) || DeviceKinds.IsScreen(device.Kind))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Pick a role");
        }

        var now = time.GetUtcNow();
        await tx.ApplyScopeAsync(SiteScope.Site(device.SiteId), cancel);
        var staff = await work.RunAsync((_, t) => Lookups.FindDemoStaffAsync(t, body.Role, device.SiteId, now, cancel), null, cancel);
        if (staff is null)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "no_demo_user", "No demo user has that role at this site");
        }

        var dto = await SessionEndpoints.StartShiftAsync(staff, staff.EligibleOn(device), device, null, null, db, actor, audit, ids, rules, now, http, cancel);
        return TypedResults.Created("/api/v1/session", dto);
    }
}
