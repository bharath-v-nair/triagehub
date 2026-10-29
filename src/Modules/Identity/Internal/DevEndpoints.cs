using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// Device enrolment for the local Compose stack, which has no enrolment screen yet: opening
/// <c>/api/v1/dev/enrol?code=…</c> in a browser redeems a seeded one-time code (<c>deploy/db/seed/dev-logins.sql</c>) through
/// the same path as <c>POST /devices/enrol</c>, then opens the app. Mapped only when the host environment is Development
/// and <c>Dev:Enrolment</c> is true; in any other environment the switch is ignored and the route does not exist.
/// </summary>
internal static class DevEndpoints
{
    public static bool Enabled(IHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() && configuration.GetValue("Dev:Enrolment", false);

    // The code travels in the query string, which the web server's access log leaves out (deploy/web/nginx.conf).
    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/dev/enrol", EnrolAsync).WithoutSession().LimitByIp();

    private static async Task<IResult> EnrolAsync(string? code, SystemWork work, TimeProvider time, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        // A GET that changes state: only a typed or pasted address (no Sec-Fetch-Site, or "none"), never a link from another page.
        var fetchSite = http.Request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite is not ("" or "none"))
        {
            return TypedResults.Text("Type or paste this address into the address bar; it does not work from a link.", statusCode: StatusCodes.Status400BadRequest);
        }

        var enrolled = string.IsNullOrWhiteSpace(code) ? null : await DeviceEndpoints.RedeemCodeAsync(code.Trim(), work, time, ids, cancel);
        if (enrolled is null)
        {
            return TypedResults.Text("Code not accepted: it may be mistyped or used already. Open the same address with the next code from deploy/db/seed/dev-logins.md, e.g. /api/v1/dev/enrol?code=dev-phone-2.", statusCode: StatusCodes.Status400BadRequest);
        }

        DeviceEndpoints.SetDeviceCookie(http, enrolled);
        return TypedResults.Redirect("/");
    }
}
