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

    internal sealed record ZoneNow(string Zone, int Here, int Waiting, int OverTarget, int? LongestWaitMinutes, int TargetMinutes);

    /// <summary>Waits that count against the Red target, in whichever zone the patient is: Red as given, or Red by the rules only.</summary>
    internal sealed record RedNow(int Over, int OverByRulesOnly, int? LongestWaitMinutes);

    internal sealed record NowFigures(int Open, IReadOnlyList<ZoneNow> Zones, RedNow Red, int RetriageOverdue, int WaitingForBed, int? LongestBedWaitMinutes,
        int AwaitingDeathConfirmation, int Deceased, int OpenOver24h);

    /// <summary>Who is here, in the groups of the board (ADR 0024 §1, ADR 0027 §8), so the two screens agree.</summary>
    internal static NowFigures Now(IReadOnlyList<OpenArrival> open, IReadOnlyDictionary<Guid, DateTimeOffset> arrived, DateTimeOffset now)
    {
        // An arrival whose time is not known has no minutes: it is never set aside, and it counts as over its target.
        var all = open.Select(a => (Open: a, Minutes: arrived.TryGetValue(a.ArrivalId, out var at) ? Targets.Minutes(at, now) : (int?)null,
            Measured: Targets.Measured(a.Zone, [.. a.RulesZones ?? [], a.Alert?.ServerZone]))).ToList();
        var toConfirm = all.Where(a => a.Open.Status == "awaiting_death_confirmation").ToList();
        var deceased = all.Except(toConfirm).Where(a => a.Open.Decision?.Kind is "died_in_ed" or "brought_dead").ToList();
        // Never a Red, given or by the rules: a Red without a decision stays in front of everyone.
        var stuck = all.Except(toConfirm).Except(deceased)
            .Where(a => a.Open.Decision is null && a.Minutes > StuckAfter.TotalMinutes && a.Measured != "red").ToList();
        var active = all.Except(toConfirm).Except(deceased).Except(stuck).ToList();
        var waiting = active.Where(a => a.Open.FirstDoctorAt is null && a.Open.Decision is null).ToList();
        var beds = active.Where(a => a.Open.Decision?.Kind is "admitted_ward" or "admitted_icu").ToList();
        var red = waiting.Where(a => a.Measured == "red" && Over(a.Minutes, "red")).ToList();
        return new(active.Count,
            [.. new[] { null, "red", "yellow", "green" }.Select(zone =>
            {
                var here = waiting.Where(a => Shown(a.Open.Zone) == zone).ToList();
                return new ZoneNow(zone ?? "none", active.Count(a => Shown(a.Open.Zone) == zone), here.Count, here.Count(a => Over(a.Minutes, a.Measured)),
                    here.Max(a => a.Minutes), Targets.Doctor(zone) ?? Targets.Triage);
            })],
            new(red.Count, red.Count(a => a.Open.Zone != "red"), red.Max(a => a.Minutes)),
            // The timer runs until the patient has left, also after a decision (ADR 0025 §7).
            active.Count(a => a.Open.TimerState is "overdue" or "critical"),
            beds.Count, beds.Max(a => (int?)Targets.Minutes(a.Open.Decision!.At, now)), toConfirm.Count, deceased.Count, stuck.Count);

        // Anything that is not Red, Yellow or Green goes with "not triaged", never with Green.
        static string? Shown(string? zone) => Targets.Zones.Contains(zone) ? zone : null;
        static bool Over(int? minutes, string? measured) => minutes is not { } m || m > (Targets.Doctor(measured) ?? Targets.Triage);
    }
}
