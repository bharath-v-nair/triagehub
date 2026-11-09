using System.Globalization;
using System.Text;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Synthetic;

/// <summary>One stepped-wedge period of one site (<c>trial.site_mode_period</c>).</summary>
public sealed record SchedulePeriod(int SiteNo, int Index, string Mode, DateOnly StartsOn, DateOnly EndsOn);

/// <summary>
/// One closed day at one site (<c>trial.site_day_summary</c>): counts, and door-to-triage as a <see cref="MinuteHistogram"/>
/// so any run of days gives an exact median.
/// </summary>
public sealed record DaySummary(int SiteNo, DateOnly Day, string SiteMode, int Arrivals, int Triaged, int Complete, int RetriageDue,
    int RetriageOnTime, int[] DoorToTriage);

/// <summary>
/// The trial's history for the S8 overview (step 1.11): the stepped-wedge schedule and a rollup per site per closed day
/// from the trial start, drawn from the same labelled parameters as the arrivals (same volumes, the same invented trial
/// effect) without generating every arrival. In production a nightly job writes these rollups from the rows; the demo has
/// only the last hours as rows, so the history comes from here. Seeded per site and day: same seed, same rollups.
/// </summary>
public static class History
{
    public static IReadOnlyList<SchedulePeriod> Schedule(Parameters parameters)
    {
        var start = TrialStart(parameters);
        var days = (int)parameters.Number("trial", "periodDays");
        var sites = parameters.Sites.Count;
        return [.. from site in Enumerable.Range(1, sites)
                   from index in Enumerable.Range(0, sites + 1)
                   select new SchedulePeriod(site, index, index >= site ? "triagehub" : "control",
                       start.AddDays(index * days), start.AddDays((index + 1) * days - 1))];
    }

    /// <summary>A rollup per site for each day from the trial start up to the day before <paramref name="today"/>.</summary>
    public static IEnumerable<DaySummary> Days(Parameters parameters, ulong seed, DateOnly today, double scale = 1.0)
    {
        var schedule = Schedule(parameters);
        var sites = parameters.Sites;
        for (var n = 1; n <= sites.Count; n++)
        {
            for (var day = TrialStart(parameters); day < today; day = day.AddDays(1))
            {
                var mode = schedule.FirstOrDefault(p => p.SiteNo == n && p.StartsOn <= day && day <= p.EndsOn)?.Mode ?? "triagehub";
                yield return Day(parameters, seed, n, day, mode, sites[n - 1].PerDay * scale);
            }
        }
    }

    public static string Sql(IReadOnlyList<SchedulePeriod> schedule, IEnumerable<DaySummary> days)
    {
        var sql = new StringBuilder(SqlWriter.Begin);
        sql.Append("insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic) values\n");
        sql.AppendJoin(",\n", schedule.Select(p => Invariant($"('{Ids.Site(p.SiteNo)}', {p.Index}, '{p.Mode}', '{p.StartsOn:yyyy-MM-dd}', '{p.EndsOn:yyyy-MM-dd}', true)")));
        sql.Append("\non conflict do nothing;\n");
        foreach (var chunk in days.Chunk(500))
        {
            sql.Append("insert into trial.site_day_summary (site_id, day, site_mode, arrivals, triaged, complete, retriage_due, retriage_on_time, door_to_triage_minutes, is_synthetic) values\n");
            sql.AppendJoin(",\n", chunk.Select(d => Invariant(
                $"('{Ids.Site(d.SiteNo)}', '{d.Day:yyyy-MM-dd}', '{d.SiteMode}', {d.Arrivals}, {d.Triaged}, {d.Complete}, {d.RetriageDue}, {d.RetriageOnTime}, '{{{string.Join(',', d.DoorToTriage)}}}', true)")));
            sql.Append("\non conflict do nothing;\n");
        }

        return sql.Append(SqlWriter.Commit).ToString();
    }

    private static DaySummary Day(Parameters parameters, ulong seed, int site, DateOnly day, string mode, double perDay)
    {
        var rng = Rng.For(seed, Invariant($"history:S{site:00}:{day:yyyy-MM-dd}"));
        var sunday = day.DayOfWeek == DayOfWeek.Sunday ? parameters.Number("sundayFactor") : 1;
        var arrivals = rng.Poisson(perDay * sunday);
        var histogram = new int[MinuteHistogram.Buckets];
        var (triaged, complete, due, onTime) = (0, 0, 0, 0);
        for (var i = 0; i < arrivals; i++)
        {
            complete += rng.Chance(parameters.Number("trial", "completeShare", mode)) ? 1 : 0;
            if (rng.Chance(parameters.Number("broughtDeadShare")))
            {
                continue;
            }

            // As the arrivals: the site's median door-to-triage for the period, halved for Red, with the log-normal spread.
            var zone = rng.Weighted([.. parameters.Mix("zoneSplit")]);
            var median = Generator.DoorToTriageMedian(parameters, seed, site, day, mode) * (zone == "red" ? 0.5 : 1);
            histogram[MinuteHistogram.Bucket(Math.Max(1, rng.LogNormal(median, parameters.Number("spread"))))]++;
            triaged++;
            if (rng.Chance(parameters.Number("trial", "retriageDueShare")))
            {
                due++;
                onTime += rng.Chance(parameters.Number("trial", "retriageOnTimeShare", mode)) ? 1 : 0;
            }
        }

        return new(site, day, mode, arrivals, triaged, complete, due, onTime, histogram);
    }

    private static DateOnly TrialStart(Parameters parameters) => DateOnly.Parse(parameters.Text("trial", "trialStart"), CultureInfo.InvariantCulture);

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
