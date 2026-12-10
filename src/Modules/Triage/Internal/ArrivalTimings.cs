using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// First triage (seq 1, clinical time) and first doctor (<c>arrival_state.first_doctor_at</c>) by arrival id, from Triage's own
/// tables only; the caller gets the arrival times from Registration's contract (ADR 0002: no read of another module's tables).
/// A brought-dead arrival has no times (ADR 0027 §9): it never counts in door-to-triage or door-to-doctor.
/// </summary>
internal sealed class ArrivalTimings(TriageDbContext db) : IArrivalTimings
{
    public async Task<IReadOnlyList<ArrivalTiming>> ListAsync(IReadOnlyCollection<Guid> arrivalIds, CancellationToken cancellationToken)
    {
        var dead = await db.Dispositions.AsNoTracking().Where(d => d.Kind == "brought_dead" && arrivalIds.Contains(d.ArrivalId))
            .Select(d => d.ArrivalId).ToListAsync(cancellationToken);
        arrivalIds = [.. arrivalIds.Except(dead)];
        var triaged = await db.Triages.AsNoTracking().Where(t => t.Seq == 1 && arrivalIds.Contains(t.ArrivalId))
            .Select(t => new { t.ArrivalId, t.ClinicalAt }).ToDictionaryAsync(t => t.ArrivalId, t => t.ClinicalAt, cancellationToken);
        var seen = await db.States.AsNoTracking().Where(s => s.FirstDoctorAt != null && arrivalIds.Contains(s.ArrivalId))
            .Select(s => new { s.ArrivalId, s.FirstDoctorAt }).ToDictionaryAsync(s => s.ArrivalId, s => s.FirstDoctorAt, cancellationToken);
        return [.. triaged.Keys.Union(seen.Keys).Select(id =>
            new ArrivalTiming(id, triaged.TryGetValue(id, out var t) ? t : null, seen.GetValueOrDefault(id)))];
    }
}
