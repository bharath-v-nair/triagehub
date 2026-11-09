namespace TriageHub.Modules.Triage.Contracts;

/// <summary>When an arrival was first triaged (the first triage's clinical time) and first seen by a doctor; null while not yet.</summary>
public sealed record ArrivalTiming(Guid ArrivalId, DateTimeOffset? FirstTriageAt, DateTimeOffset? FirstDoctorAt);

/// <summary>First-triage and first-doctor times for the S8 overview; runs in the request transaction under its scope.</summary>
public interface IArrivalTimings
{
    /// <summary>The times of these arrivals; an arrival with neither a triage nor a doctor yet is left out.</summary>
    Task<IReadOnlyList<ArrivalTiming>> ListAsync(IReadOnlyCollection<Guid> arrivalIds, CancellationToken cancellationToken);
}
