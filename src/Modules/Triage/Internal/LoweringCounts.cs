using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// One query, grouped in the database by site, IST day, triager and, for lowered triages, the reason as stored (a row from
/// before ADR 0023 has joined text only, mapped as an older app's text is). The per-site and per-triager answers both sum
/// these groups, so they always agree. Every triage row counts, re-triages included (ADR 0023 §6: lowered triages ÷ all
/// triages). A stub row whose arrival was later registered is left out: the merge appended a copy under the real arrival
/// (the table is append-only), and that copy is the one counted. A triage on a brought-dead arrival never counts (ADR 0027 §9).
/// </summary>
internal sealed class LoweringCounts(TriageDbContext db) : ILoweringCounts
{
    public async Task<IReadOnlyList<LoweringDay>> ByDayAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> excludedArrivals,
        CancellationToken cancellationToken)
    {
        var groups = await GroupsAsync(from, to, excludedArrivals, cancellationToken);
        return [.. groups.GroupBy(g => (g.SiteId, g.Day)).Select(day =>
        {
            var (triages, lowered, reasons) = Sum(day);
            return new LoweringDay(day.Key.SiteId, day.Key.Day, triages, lowered, reasons);
        })];
    }

    public async Task<IReadOnlyList<LoweringTriagerDay>> ByTriagerAsync(DateOnly from, DateOnly to,
        IReadOnlyCollection<Guid> excludedArrivals, CancellationToken cancellationToken)
    {
        var groups = await GroupsAsync(from, to, excludedArrivals, cancellationToken);
        // Per site and role, staff numbered by their first triage ever received there: every row counts, whatever the period
        // or exclusions asked for, so a later triage never moves an earlier code. received_at is the server's clock, so a
        // late-synced triage cannot slip in ahead of staff already numbered.
        var numbers = (await db.Database.SqlQuery<NumberRow>($"""
            select site_id as "SiteId", triaged_by_role as "Role", triaged_by as "TriagedBy",
                   row_number() over (partition by site_id, triaged_by_role order by min(received_at), triaged_by)::int as "Number"
              from triage.triage
             group by site_id, triaged_by_role, triaged_by
            """).ToListAsync(cancellationToken)).ToDictionary(n => (n.SiteId, n.Role, n.TriagedBy), n => $"{n.Role} {n.Number:00}");

        return [.. groups.GroupBy(g => (g.SiteId, g.Day, Triager: numbers[(g.SiteId, g.Role, g.TriagedBy)])).Select(day =>
        {
            var (triages, lowered, reasons) = Sum(day);
            return new LoweringTriagerDay(day.Key.SiteId, day.Key.Day, day.Key.Triager, triages, lowered, reasons);
        })];
    }

    private static (int Triages, int Lowered, IReadOnlyDictionary<string, int> Reasons) Sum(IEnumerable<GroupRow> groups)
    {
        var rows = groups.ToList();
        var reasons = rows.Where(g => g.Lowered).GroupBy(g => ZoneLowering.ReasonOf(g.Code, g.LegacyReason))
            .ToDictionary(r => r.Key, r => r.Sum(g => g.Count));
        return (rows.Sum(g => g.Count), reasons.Values.Sum(), LoweringReasons.Codes.ToDictionary(c => c, c => reasons.GetValueOrDefault(c)));
    }

    private async Task<List<GroupRow>> GroupsAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> excludedArrivals,
        CancellationToken cancellationToken)
    {
        var start = IstMidnight(from);
        var end = IstMidnight(to.AddDays(1));
        var excluded = excludedArrivals.ToArray();
        // The lowering test is ZoneLowering.IsLowering in SQL; a check constraint keeps both zones to red/yellow/green
        // (plus incomplete for the suggestion), so neither side meets a null or another zone.
        return await db.Database.SqlQuery<GroupRow>($"""
            select site_id as "SiteId", day as "Day", role as "Role", triaged_by as "TriagedBy", lowered as "Lowered",
                   case when lowered then code end as "Code", case when lowered then legacy end as "LegacyReason", count(*)::int as "Count"
              from (select t.site_id, (t.clinical_at at time zone 'Asia/Kolkata')::date as day, t.triaged_by_role as role, t.triaged_by,
                           (t.suggested_zone = 'red' and t.confirmed_zone <> 'red')
                             or (t.suggested_zone in ('yellow', 'incomplete') and t.confirmed_zone = 'green') as lowered,
                           t.override_reason_code as code, t.override_reason as legacy
                      from triage.triage t
                     where t.clinical_at >= {start} and t.clinical_at < {end} and t.arrival_id <> all ({excluded})
                       and not exists (select 1 from triage.disposition d where d.arrival_id = t.arrival_id and d.kind = 'brought_dead')
                       and not ('stub_unmatched' = any (t.validation_flags)
                                and exists (select 1 from triage.triage m where m.site_id = t.site_id and m.stub_arrival_id = t.arrival_id))) r
             group by 1, 2, 3, 4, 5, 6, 7
            """).ToListAsync(cancellationToken);
    }

    /// <summary>The start of an IST day, in UTC (the database driver writes UTC only).</summary>
    private static DateTimeOffset IstMidnight(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(5.5)).ToUniversalTime();

    private sealed class GroupRow
    {
        public Guid SiteId { get; init; }

        public DateOnly Day { get; init; }

        public required string Role { get; init; }

        public Guid TriagedBy { get; init; }

        public bool Lowered { get; init; }

        public string? Code { get; init; }

        public string? LegacyReason { get; init; }

        public int Count { get; init; }
    }

    private sealed class NumberRow
    {
        public Guid SiteId { get; init; }

        public required string Role { get; init; }

        public Guid TriagedBy { get; init; }

        public int Number { get; init; }
    }
}
