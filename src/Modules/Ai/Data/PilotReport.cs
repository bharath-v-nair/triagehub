using System.Globalization;

namespace TriageHub.Modules.Ai.Data;

/// <summary>The weekly pilot report's measures (ADR 0030) for weeks <c>FromWeek</c>-<c>ToWeek</c>.</summary>
/// <param name="Arrivals">Arrivals that are not possible duplicates; null when the whole result was a small group.</param>
/// <param name="Coverage">App-triaged ÷ arrivals in live shifts (a shift with at least one app triage); null when none was live.</param>
/// <param name="RangeWarnings">Null when 1-4 (small-number suppression).</param>
internal sealed record PilotWeekReport(int FromWeek, int ToWeek, int? Arrivals, decimal? Coverage, decimal? NightCoverage, decimal? Completeness,
    double? MedianTriageMinutes, decimal? DuplicateShare, int? RangeWarnings, int Outages);

/// <summary>
/// The weekly pilot report (ADR 0032): fixed SQL in the code, not a model's, run through the same guard, role, transaction
/// and suppression as any question. It needs no model, so it works with AI off or over budget.
/// </summary>
internal static class PilotReport
{
    // Live shifts are found from the rows: a shift (by the day it began) with at least one app triage, in any week.
    private const string Visits = """
        with v as (
          select *, (shift_day, shift) in (select shift_day, shift from analytics.visit where triaged_in_app) as live
            from analytics.visit
           where pilot_week between {0} and {1})
        select count(*) as patients,
               count(*) filter (where not is_duplicate) as arrivals,
               round(count(*) filter (where live and triaged_in_app and not is_duplicate)::numeric
                 / nullif(count(*) filter (where live and not is_duplicate), 0), 4) as coverage,
               round(count(*) filter (where live and shift = 'night' and triaged_in_app and not is_duplicate)::numeric
                 / nullif(count(*) filter (where live and shift = 'night' and not is_duplicate), 0), 4) as night_coverage,
               round(count(*) filter (where vitals_complete and not is_duplicate)::numeric
                 / nullif(count(*) filter (where vitals_complete is not null and not is_duplicate), 0), 4) as completeness,
               percentile_cont(0.5) within group (order by triage_minutes)
                 filter (where not is_duplicate and not late_entry and not triage_time_missing) as median_triage_minutes,
               round(count(*) filter (where is_duplicate)::numeric
                 / nullif(count(*) filter (where triaged_in_app and not is_duplicate), 0), 4) as duplicate_share,
               count(*) filter (where range_warning and not is_duplicate) as range_warnings
          from v
        """;

    private const string Outages = """
        select count(*) as outages from analytics.incident where kind in ('wifi_outage', 'power_cut') and pilot_week between {0} and {1}
        """;

    public static async Task<PilotWeekReport> RunAsync(DataQueryRunner runner, Guid siteId, int fromWeek, int toWeek, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fromWeek, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(toWeek, fromWeek);
        var visits = await runner.RunAsync(Checked(Visits, fromWeek, toWeek), siteId, ct);
        var outages = await runner.RunAsync(Checked(Outages, fromWeek, toWeek), siteId, ct);
        var row = visits.Rows.Count == 1 ? visits.Rows[0] : new object?[visits.Columns.Count];
        object? Cell(string name) => row[visits.Columns.ToList().IndexOf(name)];
        return new(fromWeek, toWeek, Count(Cell("arrivals")), Cell("coverage") as decimal?, Cell("night_coverage") as decimal?,
            Cell("completeness") as decimal?, Cell("median_triage_minutes") as double?, Cell("duplicate_share") as decimal?,
            Count(Cell("range_warnings")), Count(outages.Rows[0][0]) ?? 0);
    }

    private static SqlCheck Checked(string sql, int fromWeek, int toWeek)
    {
        var check = SqlGuard.Check(string.Format(CultureInfo.InvariantCulture, sql, fromWeek, toWeek), weeklyReport: true);
        return check.Allowed ? check : throw new InvalidOperationException($"The report's own SQL was blocked: {check.Code} {check.Detail}");
    }

    private static int? Count(object? value) => value is long n ? checked((int)n) : null;
}
