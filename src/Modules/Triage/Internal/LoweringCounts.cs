using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// One query, grouped in the database by site, IST day and, for lowered triages, the reason as stored (a row from before
/// ADR 0023 has joined text only, mapped as an older app's text is). Every triage row counts, re-triages included (ADR 0023
/// §6: lowered triages ÷ all triages). A stub row whose arrival was later registered is left out: the merge appended a copy
/// under the real arrival (the table is append-only), and that copy is the one counted.
/// </summary>
internal sealed class LoweringCounts(TriageDbContext db) : ILoweringCounts
{
    public async Task<IReadOnlyList<LoweringDay>> ByDayAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> excludedArrivals,
        CancellationToken cancellationToken)
    {
        var start = IstMidnight(from);
        var end = IstMidnight(to.AddDays(1));
        var excluded = excludedArrivals.ToArray();
        // The lowering test is ZoneLowering.IsLowering in SQL; a check constraint keeps both zones to red/yellow/green
        // (plus incomplete for the suggestion), so neither side meets a null or another zone.
        var groups = await db.Database.SqlQuery<GroupRow>($"""
            select site_id as "SiteId", day as "Day", lowered as "Lowered", case when lowered then code end as "Code",
                   case when lowered then legacy end as "LegacyReason", count(*)::int as "Count"
              from (select t.site_id, (t.clinical_at at time zone 'Asia/Kolkata')::date as day,
                           (t.suggested_zone = 'red' and t.confirmed_zone <> 'red')
                             or (t.suggested_zone in ('yellow', 'incomplete') and t.confirmed_zone = 'green') as lowered,
                           t.override_reason_code as code, t.override_reason as legacy
                      from triage.triage t
                     where t.clinical_at >= {start} and t.clinical_at < {end} and t.arrival_id <> all ({excluded})
                       and not ('stub_unmatched' = any (t.validation_flags)
                                and exists (select 1 from triage.triage m where m.site_id = t.site_id and m.stub_arrival_id = t.arrival_id))) r
             group by 1, 2, 3, 4, 5
            """).ToListAsync(cancellationToken);

        return [.. groups.GroupBy(g => (g.SiteId, g.Day)).Select(day =>
        {
            var reasons = day.Where(g => g.Lowered).GroupBy(g => ZoneLowering.ReasonOf(g.Code, g.LegacyReason))
                .ToDictionary(r => r.Key, r => r.Sum(g => g.Count));
            return new LoweringDay(day.Key.SiteId, day.Key.Day, day.Sum(g => g.Count), reasons.Values.Sum(),
                LoweringReasons.Codes.ToDictionary(c => c, c => reasons.GetValueOrDefault(c)));
        })];
    }

    /// <summary>The start of an IST day, in UTC (the database driver writes UTC only).</summary>
    private static DateTimeOffset IstMidnight(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(5.5)).ToUniversalTime();

    private sealed class GroupRow
    {
        public Guid SiteId { get; init; }

        public DateOnly Day { get; init; }

        public bool Lowered { get; init; }

        public string? Code { get; init; }

        public string? LegacyReason { get; init; }

        public int Count { get; init; }
    }
}
