using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Trial.Internal;

/// <summary>The sites on the setup screen (S18, ADR 0036): the central admin can change name and district; the code, the number of sites and the plan
/// cannot change. A hospital admin reads the own hospital only (ADR 0049).</summary>
internal static class SiteEndpoints
{
    internal sealed record SiteBody(string? Name, string? District);

    public static void Map(IEndpointRouteBuilder api)
    {
        var sites = api.MapGroup("/admin/sites").AllowWithoutIdempotencyKey();
        sites.MapGet("", async Task<IResult> (RequestSession session, TrialDbContext db, CancellationToken cancel) =>
            !session.IsCentralAdmin && (session.IsCentral || !session.InRole("Admin")) ? Forbidden()
            : TypedResults.Ok(await db.Sites.AsNoTracking().Where(s => session.IsCentralAdmin || s.Id == session.SiteId).OrderBy(s => s.Code).Select(s => new { s.Id, s.Code, s.Name, s.District, s.IsLead }).ToListAsync(cancel)));
        sites.MapPut("/{id:guid}", SaveAsync);
    }

    private static async Task<IResult> SaveAsync(Guid id, SiteBody body, RequestSession session, RequestActor actor, IServiceScopeFactory scopes, CancellationToken cancel)
    {
        if (!session.IsCentralAdmin)
        {
            return Forbidden();
        }

        var (name, district) = (body.Name?.Trim(), string.IsNullOrWhiteSpace(body.District) ? null : body.District.Trim());
        if (name is not { Length: >= 2 and <= 80 } || district?.Length > 80)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_site", "A hospital has a name of 2 to 80 characters and a district of up to 80");
        }

        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancel);
        scope.ServiceProvider.GetRequiredService<RequestActor>().Set(actor.StaffId!.Value, actor.Role ?? "", actor.DeviceId);
        await using var update = transaction.CreateCommand("update trial.site set name = $2, district = $3 where id = $1", id, name, district);
        if (await update.ExecuteNonQueryAsync(cancel) == 0)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No site with this id");
        }

        await scope.ServiceProvider.GetRequiredService<AuditWriter>().WriteAsync(
            [new AuditEntry("site.changed", "trial.site", id.ToString(), id, null, new JsonObject { ["name"] = name, ["district"] = district })], cancel);
        await transaction.CommitAsync(cancel);
        return TypedResults.NoContent();
    }

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The central admin manages hospitals");
}
