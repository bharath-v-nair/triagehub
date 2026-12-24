using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Triage.Contracts;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// S9 hospital dashboard: <c>GET /hospital/today</c>, how the ED of the manager's own hospital is now and today. Counts and
/// minutes only, no patient and no staff member; so a poll writes no audit row, as on live ops.
/// </summary>
internal static class HospitalEndpoints
{
    /// <summary>Open longer than this without a decision: probably left, so listed apart, as on the boards (ADR 0024 §1).</summary>
    private static readonly TimeSpan StuckAfter = TimeSpan.FromHours(24);

    private static readonly TimeSpan Ist = new(5, 30, 0);

    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/hospital/today", TodayAsync);

    private static async Task<IResult> TodayAsync(RequestSession session, RequestTransaction transaction, IOpenArrivals open, IArrivals arrivals,
        ISiteDirectory sites, TimeProvider time, CancellationToken cancel)
    {
        if (!session.InRole("HospitalManager") || session.SiteId is not { } siteId)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The hospital dashboard is for the hospital's manager");
        }

        var now = time.GetUtcNow();
        var local = now.ToOffset(Ist);
        var start = new DateTimeOffset(local.Date, Ist);
        var today = DateOnly.FromDateTime(local.Date);
        var site = (await sites.ListAsync(cancel)).FirstOrDefault(s => s.Id == siteId);
        var here = await open.ListAsync(siteId, now, cancel);
        var arrived = (await arrivals.ListAsync([.. here.Select(a => a.ArrivalId)], cancel)).ToDictionary(a => a.Id, a => a.ArrivedAt);
        var visits = await FiguresQuery.VisitsAsync(transaction, siteId, start, start.AddDays(1), cancel);
        var typical = await TypicalDay.ReadAsync(transaction, siteId, today, cancel);
        var byHour = visits.CountBy(v => v.ArrivedAt.ToOffset(Ist).Hour).ToDictionary();

        return TypedResults.Ok(new
        {
            asOf = now,
            today,
            siteCode = site?.Code ?? "",
            siteName = site?.Name ?? "",
            targets = new { triageMinutes = Targets.Triage, red = Targets.Doctor("red"), yellow = Targets.Doctor("yellow"), green = Targets.Doctor("green"), provisional = true },
            now = Now(here, arrived, now),
            figures = SiteFigures.From(visits, now),
            arrivals = new
            {
                soFar = visits.Count,
                typicalSoFar = typical?.By(local.TimeOfDay),
                typicalPerDay = typical is null ? (double?)null : Math.Round(typical.PerDay, 1),
                typicalDays = typical?.Days,
                // An hour that has not come yet has no count: 0 would read as "nobody came".
                hours = Enumerable.Range(0, 24).Select(h => new { hour = h, count = h > local.Hour ? (int?)null : byHour.GetValueOrDefault(h), typical = typical?.ByHour[h] }),
            },
        });
    }

    private static object Now(IReadOnlyList<OpenArrival> open, Dictionary<Guid, DateTimeOffset> arrived, DateTimeOffset now)
    {
        // A patient whose arrival time is not known counts as waiting for 0 minutes, but always counts.
        var all = open.Select(a => (Open: a, Minutes: arrived.TryGetValue(a.ArrivalId, out var at) ? Targets.Minutes(at, now) : 0)).ToList();
        var deaths = all.Where(a => a.Open.Status == "awaiting_death_confirmation").ToList();
        var stuck = all.Except(deaths).Where(a => a.Open.Decision is null && a.Minutes > StuckAfter.TotalMinutes).ToList();
        var active = all.Except(deaths).Except(stuck).ToList();
        var beds = active.Where(a => a.Open.Decision?.Kind is "admitted_ward" or "admitted_icu").ToList();
        return new
        {
            open = active.Count,
            zones = new[] { null, "red", "yellow", "green" }.Select(zone =>
            {
                // Anything that is not Red, Yellow or Green goes with "not triaged", never with Green.
                var inZone = active.Where(a => (Targets.Zones.Contains(a.Open.Zone) ? a.Open.Zone : null) == zone).ToList();
                var waiting = inZone.Where(a => zone is null || (a.Open.FirstDoctorAt is null && a.Open.Decision is null)).ToList();
                return new
                {
                    zone = zone ?? "none",
                    here = inZone.Count,
                    waiting = waiting.Count,
                    overTarget = waiting.Count(a => a.Minutes > (zone is null ? Targets.Triage : Targets.Doctor(Targets.Measured(zone, a.Open.Alert?.ServerZone)))),
                    longestWaitMinutes = waiting.Count == 0 ? (int?)null : waiting.Max(a => a.Minutes),
                    targetMinutes = Targets.Doctor(zone) ?? Targets.Triage,
                };
            }),
            retriageOverdue = active.Count(a => a.Open.Decision is null && a.Open.TimerState is "overdue" or "critical"),
            waitingForBed = beds.Count,
            longestBedWaitMinutes = beds.Count == 0 ? (int?)null : beds.Max(a => Targets.Minutes(a.Open.Decision!.At, now)),
            awaitingDeathConfirmation = deaths.Count,
            openOver24h = stuck.Count,
        };
    }
}
