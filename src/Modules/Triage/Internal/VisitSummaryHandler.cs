using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Integration.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// Queues the eHealth visit summary (ADR 0017, LLD §4.9) when a disposition commits, and again for the patient's closed
/// visits when a UHID is linked (a summary waits as <c>uhid_pending</c> until then). Runs in the outbox dispatcher and
/// hands Integration the visit's facts; the FHIR shape, the sending, its timeout and retries are Integration's (ADR 0012),
/// so an eHealth outage never holds up the change feed.
/// </summary>
internal sealed class VisitSummaryHandler(TriageDbContext db, IArrivals arrivals, IEhealthVisitSummaries summaries) : IOutboxHandler
{
    public async Task HandleAsync(OutboxMessage message, RequestTransaction transaction, CancellationToken cancellationToken)
    {
        if (message.Type is not ("DispositionRecorded" or "ArrivalPatientLinked") || await arrivals.FindAsync(Guid.Parse(message.EntityId), cancellationToken) is not { } arrival)
        {
            return;
        }

        IEnumerable<ArrivalRef> visits = message.Type == "DispositionRecorded" ? [arrival] : [arrival, .. await arrivals.ListSamePatientAsync(arrival.Id, cancellationToken)];
        var uhid = await arrivals.UhidAsync(arrival.Id, cancellationToken);
        foreach (var visit in visits)
        {
            if (await FactsAsync(visit, cancellationToken) is { } facts)
            {
                await summaries.QueueAsync(facts, uhid, cancellationToken);
            }
        }
    }

    /// <summary>What ADR 0017 sends, from Triage's records; null until the arrival has a disposition. Vitals are the latest triage's numeric inputs.</summary>
    private async Task<VisitSummaryFacts?> FactsAsync(ArrivalRef arrival, CancellationToken cancellationToken)
    {
        if (await db.Dispositions.AsNoTracking().FirstOrDefaultAsync(d => d.ArrivalId == arrival.Id, cancellationToken) is not { } disposition)
        {
            return null;
        }

        var state = await db.States.AsNoTracking().FirstOrDefaultAsync(s => s.ArrivalId == arrival.Id, cancellationToken);
        var triage = state?.LatestTriageId is { } triageId ? await db.Triages.AsNoTracking().FirstOrDefaultAsync(t => t.Id == triageId, cancellationToken) : null;
        var vitals = new Dictionary<string, decimal>();
        if (triage is not null && JsonNode.Parse(triage.Inputs) is JsonObject inputs)
        {
            foreach (var (name, value) in inputs)
            {
                if (value is JsonValue number && number.GetValueKind() == JsonValueKind.Number)
                {
                    vitals[name] = number.GetValue<decimal>();
                }
            }
        }

        var diagnosis = DoctorEndpoints.Latest(await db.Assessments.AsNoTracking().Where(a => a.ArrivalId == arrival.Id).ToListAsync(cancellationToken))?.ProvisionalDiagnosis;
        return new VisitSummaryFacts(arrival.Id, arrival.SiteId, arrival.ArrivedAt, disposition.At, disposition.Kind, state?.CurrentZone, state?.CurrentZoneAt,
            triage?.ClinicalAt, vitals, diagnosis);
    }
}
