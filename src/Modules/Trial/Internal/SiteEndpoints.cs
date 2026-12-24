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

/// <summary>The sites on the setup screen (S18, ADR 0036): the name and district can change; the code, the number of sites and the plan cannot.</summary>
internal static class SiteEndpoints
{
    internal sealed record SiteBody(string? Name, string? District);

    public static void Map(IEndpointRouteBuilder api)
    {
        var sites = api.MapGroup("/admin/sites").AllowWithoutIdempotencyKey().AddEndpointFilter(async (invocation, next) =>
            invocation.HttpContext.RequestServices.GetRequiredService<RequestSession>().IsCentralAdmin
                ? await next(invocation)
                : Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Setup is for the central admin"));
        sites.MapGet("", async (TrialDbContext db, CancellationToken cancel) =>
            TypedResults.Ok(await db.Sites.AsNoTracking().OrderBy(s => s.Code).Select(s => new { s.Id, s.Code, s.Name, s.District, s.IsLead }).ToListAsync(cancel)));
        sites.MapPut("/{id:guid}", SaveAsync);
    }

    private static async Task<IResult> SaveAsync(Guid id, SiteBody body, RequestActor actor, IServiceScopeFactory scopes, CancellationToken cancel)
    {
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
}
