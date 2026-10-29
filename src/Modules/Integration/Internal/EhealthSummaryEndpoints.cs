using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Integration.Internal;

/// <summary>
/// The visit summary's status and payload (LLD §4.9): doctors and admins read it (an audited record view) and re-queue a
/// failed one. RLS hides another site's summary (404); an arrival with no disposition yet has none (404).
/// </summary>
internal static class EhealthSummaryEndpoints
{
    private static readonly string[] Roles = ["Doctor", "Admin"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/arrivals/{arrivalId:guid}/ehealth-summary", GetAsync);
        api.MapPost("/arrivals/{arrivalId:guid}/ehealth-summary", RequeueAsync);
    }

    private static async Task<IResult> GetAsync(Guid arrivalId, HttpContext http, IntegrationDbContext db, ICommandAuthor authors, AuditWriter audit, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Roles))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Doctors and admins only");
        }

        if (await db.VisitSummaries.AsNoTracking().FirstOrDefaultAsync(s => s.ArrivalId == arrivalId, cancel) is not { } summary)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No visit summary for this arrival");
        }

        await audit.WriteAsync([new AuditEntry("record.view", "integration.ehealth_visit_summary", arrivalId.ToString(), null, null, new JsonObject { ["status"] = summary.Status })], cancel);
        return TypedResults.Ok(Summary(summary));
    }

    private static async Task<IResult> RequeueAsync(
        Guid arrivalId, HttpContext http, IntegrationDbContext db, RequestTransaction transaction, ICommandAuthor authors, TimeProvider time, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Roles) || transaction.Scope?.Kind != "site")
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "A doctor or admin of the site re-queues a summary");
        }

        if (await db.VisitSummaries.FirstOrDefaultAsync(s => s.ArrivalId == arrivalId, cancel) is not { } summary)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No visit summary for this arrival");
        }

        if (summary.Status != "failed")
        {
            return Problems.Result(StatusCodes.Status409Conflict, "not_failed", "Only a failed summary is re-queued; this one is " + summary.Status);
        }

        // A fresh run of attempts; the audit log keeps the earlier run's update.
        (summary.Status, summary.NextAttemptAt, summary.Attempts) = ("queued", time.GetUtcNow(), 0);
        await db.SaveChangesAsync(cancel);
        return TypedResults.Accepted($"/api/v1/arrivals/{arrivalId}/ehealth-summary", Summary(summary));
    }

    private static object Summary(VisitSummary s) => new { s.Status, s.Attempts, s.SentAt, fhirBundle = JsonNode.Parse(s.Payload) };
}
