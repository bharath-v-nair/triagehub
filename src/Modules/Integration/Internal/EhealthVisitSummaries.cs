using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Modules.Integration.Internal;

internal sealed class EhealthVisitSummaries(IntegrationDbContext db, IIdGenerator ids, TimeProvider time) : IEhealthVisitSummaries
{
    public async Task QueueAsync(VisitSummaryFacts facts, string? uhid, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        // Locked, so a send the sender is recording finishes first and a summary just sent is seen as sent (never sent twice).
        var summary = (await db.VisitSummaries.FromSql($"select * from integration.ehealth_visit_summary where arrival_id = {facts.ArrivalId} for update")
            .ToListAsync(cancellationToken)).SingleOrDefault();
        if (summary is { Status: "sent" })
        {
            return;
        }

        if (summary is null)
        {
            summary = new VisitSummary { Id = ids.NewId(), ArrivalId = facts.ArrivalId, SiteId = facts.SiteId, Payload = "", Status = "", QueuedAt = now };
            db.VisitSummaries.Add(summary);
        }
        else if (summary.Status == "failed")
        {
            summary.Attempts = 0;
        }

        (summary.Uhid, summary.Payload, summary.Status, summary.NextAttemptAt) = (uhid, FhirVisitSummary.Build(facts, uhid).ToJsonString(), uhid is null ? "uhid_pending" : "queued", now);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// The fake eHealth endpoint: accepts every bundle and returns a made-up reference. <c>Ehealth:FakeFail=true</c> makes it
/// fail like an outage, for retry tests. The link points at a reserved <c>.invalid</c> host, never a real one.
/// </summary>
internal sealed class FakeEhealthVisitSummary(IConfiguration configuration) : IEhealthVisitSummary
{
    public Task<string> SendAsync(Guid summaryId, string uhid, JsonObject bundle, CancellationToken cancellationToken) =>
        configuration.GetValue("Ehealth:FakeFail", false)
            ? throw new HttpRequestException("The fake eHealth endpoint is down")
            : Task.FromResult($"fake-{summaryId}");

    public Uri? PatientRecordLink(string? uhid) => uhid is null ? null : new Uri($"https://ehealth.fake.invalid/patients/{Uri.EscapeDataString(uhid)}");
}
