using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Trial.Internal;

/// <summary>
/// S8 seven-site overview (step 1.11, users-and-screens §3: "is the trial on track?"). Per site: the planned mode today,
/// today's arrivals and median waits read live, the last 7 closed days from the daily rollups, and one cell per
/// stepped-wedge period. Aggregates only: no arrival, patient or staff field. Central trial roles only (ADR 0006); the
/// central scope reads every site and the read is audited. A closed day is always read from its rollup and today from the
/// rows, so no arrival counts twice. The lowering rate (ADR 0023 §6) is read live from the triages for every period: there
/// is no rollup of it.
/// </summary>
internal static class OverviewEndpoints
{
    /// <summary>The central roles with the overview as a screen (web <c>ROUTE_ROLES.overview</c>).</summary>
    private static readonly string[] Readers = ["PI", "Coordinator", "ClinicalArchitect", "Biostatistician", "Analyst", "FieldCoordinator", "Admin"];

    private static readonly TimeSpan Ist = new(5, 30, 0);

    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/overview/sites", SitesAsync);

    private static async Task<IResult> SitesAsync(RequestSession session, TrialDbContext db, IArrivals arrivals, IArrivalTimings timings,
        ILoweringCounts lowerings, AuditWriter audit, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsCentral || !session.Roles.Any(Readers.Contains))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The seven-site overview is for the central trial team");
        }

        var now = time.GetUtcNow();
        var start = new DateTimeOffset(now.ToOffset(Ist).Date, Ist);
        var today = DateOnly.FromDateTime(start.DateTime);
        var sites = await db.Sites.AsNoTracking().OrderBy(s => s.Code).ToListAsync(cancel);
        var periods = await db.Periods.AsNoTracking().ToListAsync(cancel);
        var firstDay = periods.Count == 0 ? today : periods.Min(p => p.PlannedStartsOn);
        var rollups = await db.Rollups.AsNoTracking().Where(d => d.Day >= firstDay.AddDays(-7) && d.Day < today).ToListAsync(cancel);
        var todays = await arrivals.ListArrivedBetweenAsync(start.ToUniversalTime(), start.AddDays(1).ToUniversalTime(), cancel);
        var times = (await timings.ListAsync([.. todays.Select(a => a.Id)], cancel)).ToDictionary(t => t.ArrivalId);
        // Whole-minute waits per arrival; a time that has not happened stays null (never "0 min").
        var waits = todays.Select(a => (a.SiteId,
            Triage: times.GetValueOrDefault(a.Id)?.FirstTriageAt is { } t ? MinuteHistogram.Bucket((t - a.ArrivedAt).TotalMinutes) : (int?)null,
            Doctor: times.GetValueOrDefault(a.Id)?.FirstDoctorAt is { } d ? MinuteHistogram.Bucket((d - a.ArrivedAt).TotalMinutes) : (int?)null)).ToList();

        // The wedge's columns: one per period index, dated by the earliest site's dates for that index.
        var columns = periods.GroupBy(p => p.PeriodIndex).OrderBy(g => g.Key)
            .Select(g => new { index = g.Key, startsOn = g.Min(p => p.PlannedStartsOn), endsOn = g.Max(p => p.PlannedEndsOn) }).ToList();
        var current = columns.FirstOrDefault(c => c.startsOn <= today && today <= c.endsOn)?.index;

        // Training arrivals are left out; one registered up to two days before the first period may be triaged inside it.
        var training = await arrivals.ListTrainingIdsAsync(new DateTimeOffset(firstDay.AddDays(-2).ToDateTime(TimeOnly.MinValue), Ist).ToUniversalTime(),
            start.AddDays(1).ToUniversalTime(), cancel);
        var lowering = await lowerings.ByDayAsync(firstDay, today, training, cancel);

        var result = sites.Select(site =>
        {
            var sitePeriods = periods.Where(p => p.SiteId == site.Id).OrderBy(p => p.PeriodIndex).ToList();
            var siteRollups = rollups.Where(d => d.SiteId == site.Id).ToList();
            var siteWaits = waits.Where(w => w.SiteId == site.Id).ToList();
            var siteLowering = lowering.Where(d => d.SiteId == site.Id).ToList();
            var todayTriage = Histogram(siteWaits.Select(w => w.Triage));
            var week = siteRollups.Where(d => d.Day >= today.AddDays(-7)).ToList();
            return new
            {
                siteId = site.Id,
                code = site.Code,
                name = site.Name,
                district = site.District,
                // Null when no period covers today: the screen says "not scheduled" rather than guessing a mode.
                mode = sitePeriods.FirstOrDefault(p => p.PlannedStartsOn <= today && today <= p.PlannedEndsOn)?.PlannedMode,
                switchesOn = sitePeriods.FirstOrDefault(p => p.PlannedMode == "triagehub")?.PlannedStartsOn,
                today = new
                {
                    arrivals = siteWaits.Count,
                    triaged = todayTriage.Sum(),
                    doorToTriageMinutes = MinuteHistogram.Median([todayTriage]),
                    seenByDoctor = siteWaits.Count(w => w.Doctor is not null),
                    doorToDoctorMinutes = MinuteHistogram.Median([Histogram(siteWaits.Select(w => w.Doctor))]),
                },
                last7Days = new
                {
                    days = week.Count,
                    arrivals = week.Sum(d => d.Arrivals),
                    complete = week.Sum(d => d.Complete),
                    retriageDue = week.Sum(d => d.RetriageDue),
                    retriageOnTime = week.Sum(d => d.RetriageOnTime),
                },
                periods = sitePeriods.Select(p =>
                {
                    var state = p.PlannedStartsOn > today ? "planned" : p.PlannedEndsOn < today ? "past" : "current";
                    var inPeriod = siteRollups.Where(d => d.Day >= p.PlannedStartsOn && d.Day <= p.PlannedEndsOn).ToList();
                    var withToday = state == "current";
                    return new
                    {
                        index = p.PeriodIndex,
                        mode = p.PlannedMode,
                        state,
                        arrivals = state == "planned" ? (int?)null : inPeriod.Sum(d => d.Arrivals) + (withToday ? siteWaits.Count : 0),
                        doorToTriageMinutes = state == "planned" ? null
                            : MinuteHistogram.Median(inPeriod.Select(d => d.DoorToTriageMinutes).Append(withToday ? todayTriage : [])),
                        lowering = state == "planned" ? null
                            : Lowering(siteLowering.Where(d => d.Day >= p.PlannedStartsOn && d.Day <= p.PlannedEndsOn).ToList()),
                    };
                }),
            };
        }).ToList();

        await audit.WriteAsync([new AuditEntry("record.view", "trial.overview", null, null, null, new JsonObject { ["sites"] = result.Count })], cancel);
        return TypedResults.Ok(new { asOf = now, today, currentPeriod = current, periods = columns, sites = result });
    }

    /// <summary>A period's triages, the lowered ones, and the lowered ones by reason (every code, 0 when none).</summary>
    private static object Lowering(List<LoweringDay> days) => new
    {
        triages = days.Sum(d => d.Triages),
        lowered = days.Sum(d => d.Lowered),
        reasons = LoweringReasons.Codes.ToDictionary(c => c, c => days.Sum(d => d.Reasons.GetValueOrDefault(c))),
    };

    /// <summary>The waits that exist, by minute bucket; an arrival not yet triaged or seen adds nothing.</summary>
    private static int[] Histogram(IEnumerable<int?> buckets)
    {
        var histogram = new int[MinuteHistogram.Buckets];
        foreach (var bucket in buckets.OfType<int>())
        {
            histogram[bucket]++;
        }

        return histogram;
    }
}
