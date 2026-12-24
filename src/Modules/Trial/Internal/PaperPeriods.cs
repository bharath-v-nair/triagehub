using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Trial.Internal;

internal sealed class PaperPeriods(TrialDbContext db) : IPaperPeriods
{
    public async Task<PaperPeriod?> ForSiteAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var periods = await db.Periods.AsNoTracking().Where(p => p.SiteId == siteId).ToListAsync(cancellationToken);
        var dates = SwitchDates.Of(periods, await db.Changes.AsNoTracking().Where(c => c.SiteId == siteId).ToListAsync(cancellationToken));
        var control = periods.Where(p => p.PlannedMode == "control").ToList();
        return control.Count > 0 && (dates.Actual ?? dates.PlanNow) is { } switched && control.Min(p => p.PlannedStartsOn) is var from && from < switched
            ? new(from, switched.AddDays(-1))
            : null;
    }
}
