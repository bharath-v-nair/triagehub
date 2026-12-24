namespace TriageHub.Modules.Triage.Contracts;

/// <summary>The alert of an arrival's latest triage, as the <c>TriageAlert</c> change carried it (LLD §4.2).</summary>
public sealed record TriageAlertRef(Guid TriageId, string[] Reasons, string ConfirmedZone, string? ServerZone);

/// <summary>
/// An open arrival as the board sees it (ADR 0018): no names. <see cref="Zone"/> is null until the first triage;
/// <see cref="TimerState"/> is the re-triage timer (LLD §4.3), <c>on_time</c> before the first triage. <see cref="FirstDoctorAt"/>
/// null is "not seen"; <see cref="ResponsibleDoctorId"/> is "With" (ADR 0020 §3). <see cref="RetriageDueAt"/> is the due time the
/// timer runs from (as <c>GET /board/retriage</c>, failing safe), null while the timer does not run (before the first triage).
/// <see cref="TriagedBy"/> and <see cref="TriagedByRole"/> are the latest triage's author and role (ADR 0022 §2), null before it.
/// <see cref="Decision"/> is the doctor's disposition of a patient who has not left the ED yet (ADR 0025), else null.
/// <see cref="Calls"/> is the unanswered calls since the patient was last known to be here, <see cref="LastCalledAt"/> the latest
/// counted call, and <see cref="PresumedLeft"/> asks for a hall check (ADR 0026); none of them changes the zone or the timer.
/// <see cref="RulesZones"/> is what the rules said at the latest triage, on the device and on the server, alert or not.
/// </summary>
public sealed record OpenArrival(Guid ArrivalId, string? Zone, string Stage, string Status, DateTimeOffset? NextRetriageDueAt,
    string TimerState, string? MainComplaint, TriageAlertRef? Alert, DateTimeOffset? FirstDoctorAt = null, Guid? ResponsibleDoctorId = null,
    DateTimeOffset? RetriageDueAt = null, Guid? TriagedBy = null, string? TriagedByRole = null, DecisionRef? Decision = null,
    int Calls = 0, DateTimeOffset? LastCalledAt = null, bool PresumedLeft = false, string MlcStatus = "none",
    IReadOnlyList<string>? RulesZones = null);

/// <summary>A disposition (the doctor's decision), when and by whom: the start of the boarding clock for an admission (ADR 0025 §6).</summary>
public sealed record DecisionRef(string Kind, DateTimeOffset At, Guid? DoctorId = null);

/// <summary>Every open arrival of a site for the board (ADR 0018); runs in the request transaction under its site scope.</summary>
public interface IOpenArrivals
{
    /// <summary>Every arrival of the site that is not closed, triaged or not, in no order.</summary>
    Task<IReadOnlyList<OpenArrival>> ListAsync(Guid siteId, DateTimeOffset now, CancellationToken cancellationToken);
}
