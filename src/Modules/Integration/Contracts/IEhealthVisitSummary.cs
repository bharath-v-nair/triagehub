using System.Text.Json.Nodes;

namespace TriageHub.Modules.Integration.Contracts;

/// <summary>
/// The eHealth visit-summary adapter (ADR 0012, ADR 0017); a fake in this project. A real eHealth client replaces only
/// this. Throws on failure; the sender retries.
/// </summary>
public interface IEhealthVisitSummary
{
    /// <summary>
    /// Sends a FHIR-shaped bundle for the patient with this UHID; returns eHealth's reference for it. <paramref name="summaryId"/>
    /// is the idempotency key: a resend after a lost reply must not make a second record.
    /// </summary>
    Task<string> SendAsync(Guid summaryId, string uhid, JsonObject bundle, CancellationToken cancellationToken);

    /// <summary>The "Open in eHealth" link for a patient (ADR 0017); null while the UHID is pending. TriageHub fetches nothing from it.</summary>
    Uri? PatientRecordLink(string? uhid);
}

/// <summary>
/// The ED visit as ADR 0017 lets it leave TriageHub: times, disposition, final zone, the latest triage's numeric inputs
/// (by rule-input name; Integration sends only the known vitals) and the provisional diagnosis. No name, phone, address,
/// findings, treatment or MLC.
/// </summary>
public sealed record VisitSummaryFacts(
    Guid ArrivalId, Guid SiteId, DateTimeOffset ArrivedAt, DateTimeOffset DispositionAt, string Disposition, string? Zone, DateTimeOffset? ZoneAt,
    DateTimeOffset? VitalsAt, IReadOnlyDictionary<string, decimal> Vitals, string? ProvisionalDiagnosis);

/// <summary>The visit summaries waiting to go to eHealth (LLD §4.9), kept in Integration's own table.</summary>
public interface IEhealthVisitSummaries
{
    /// <summary>
    /// Queues (or, until it is sent, replaces) the arrival's summary, in the caller's transaction: <c>uhid_pending</c> while
    /// <paramref name="uhid"/> is null, else <c>queued</c>. A summary already sent is left alone.
    /// </summary>
    Task QueueAsync(VisitSummaryFacts facts, string? uhid, CancellationToken cancellationToken);
}

/// <summary>Sends due summaries through <see cref="IEhealthVisitSummary"/> (LLD §5); the host runs it, tests call it directly.</summary>
public interface IEhealthSummarySender
{
    /// <summary>Tries each queued summary that is due once; returns how many it tried.</summary>
    Task<int> SendDueAsync(CancellationToken cancellationToken);
}
