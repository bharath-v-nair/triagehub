using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Trial.Internal;

internal sealed class PaperPeriods(TrialDbContext db) : IPaperPeriods
{
    public async Task<PaperPeriod?> ForSiteAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var periods = await db.Periods.AsNoTracking().Where(p => p.SiteId == siteId).ToListAsync(cancellationToken);
        return Of(periods, await db.Changes.AsNoTracking().Where(c => c.SiteId == siteId).ToListAsync(cancellationToken));
    }

    public async Task<IReadOnlyDictionary<Guid, PaperPeriod>> AllAsync(CancellationToken cancellationToken)
    {
        var periods = await db.Periods.AsNoTracking().ToListAsync(cancellationToken);
        var changes = (await db.Changes.AsNoTracking().ToListAsync(cancellationToken)).ToLookup(c => c.SiteId);
        return periods.GroupBy(p => p.SiteId)
            .Select(g => (Site: g.Key, Period: Of([.. g], [.. changes[g.Key]])))
            .Where(s => s.Period is not null)
            .ToDictionary(s => s.Site, s => s.Period!);
    }

    private static PaperPeriod? Of(List<SiteModePeriod> periods, List<ScheduleChange> changes)
    {
        var dates = SwitchDates.Of(periods, changes);
        var control = periods.Where(p => p.PlannedMode == "control").ToList();
        return control.Count > 0 && (dates.Actual ?? dates.PlanNow) is { } switched && control.Min(p => p.PlannedStartsOn) is var from && from < switched
            ? new(from, switched.AddDays(-1))
            : null;
    }
}
