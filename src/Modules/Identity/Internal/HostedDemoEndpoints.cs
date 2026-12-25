using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// The hosted demo's one-tap sign-in routes; the start screen itself is the web app's (<c>/start</c>, ADR 0052). Mapped only when <c>Demo:Enabled</c> is true (on in the hosted demo,
/// off by default), in any environment: the dev routes stay Development-only. The routes reuse the dev endpoints' code; what
/// is different is the roles on offer. Admin and the hospital manager are not offered, so the live link
/// never signs a visitor in as them. Staff are synthetic and share one PIN (<see cref="DevEndpoints.DevPin"/>).
/// <list type="bullet">
/// <item><c>GET /try</c> opens the start screen in a clean browser: the way out for whoever is stuck, whatever an older version
/// of the app left there · <c>GET /try/info</c> answers once the server is awake.</item>
/// <item><c>POST /try/device</c> makes this browser a device of site S01 · <c>POST /try/session</c> starts a shift for the role.</item>
/// </list>
/// </summary>
internal static class HostedDemoEndpoints
{
    public const string StartPage = "/api/v1/try";

    private static readonly string[] Roles = ["DEO", "Nurse", "Doctor", "Coordinator", "Analyst"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/try", OpenStart).WithoutSession();
        api.MapGet("/try/info", () => TypedResults.Ok(new { pin = DevEndpoints.DevPin, startPage = StartPage })).WithoutSession();
        api.MapPost("/try/device", DevEndpoints.EnrolDeviceAsync).WithoutSession().LimitByIp().AllowWithoutIdempotencyKey();
        api.MapPost("/try/session", SignInAsync).DeviceOnly().LimitByIp().AllowWithoutIdempotencyKey();
    }

    private static RedirectHttpResult OpenStart(HttpContext http)
    {
        // Site data = the app's cached version, its stored lock and names. Cookies stay: the next tap replaces them.
        http.Response.Headers["Clear-Site-Data"] = "\"storage\"";
        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Redirect("/start");
    }

    private static Task<IResult> SignInAsync(
        DevSignInRequest body, CurrentDevice currentDevice, RequestTransaction tx, RequestActor actor, SystemWork work, SessionRules rules,
        TimeProvider time, IdentityDbContext db, AuditWriter audit, IIdGenerator ids, HttpContext http, CancellationToken cancel) =>
        DevEndpoints.SignInCoreAsync(body, Roles, currentDevice, tx, actor, work, rules, time, db, audit, ids, http, cancel);
}
