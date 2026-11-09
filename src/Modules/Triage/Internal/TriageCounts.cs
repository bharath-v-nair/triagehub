using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Triage.Internal;

internal sealed class TriageCounts(TriageDbContext db) : ITriageCounts
{
    public Task<int> RuleMismatchesSinceAsync(DateTimeOffset since, CancellationToken cancellationToken) =>
        db.Triages.AsNoTracking().CountAsync(t => t.MismatchFlag && t.ReceivedAt >= since, cancellationToken);
}
