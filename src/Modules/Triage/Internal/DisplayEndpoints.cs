using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// The waiting-room display (LLD §4.7, ADR 0016, hazard H18): tokens only, never names. <c>GET /display</c> is its first
/// load and its reload after a 410; every change to a token's place on the screen also goes to the feed as a
/// <see cref="DisplayTokenChanged"/> for the display audience.
/// </summary>
internal static class DisplayEndpoints
{
    /// <summary>A registered arrival not yet triaged shows as waiting for triage for this long, so a walk-out does not stay up for days.</summary>
    private static readonly TimeSpan WaitingForTriageWindow = TimeSpan.FromHours(24);

    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/display", DisplayAsync).AllowDisplay();

    /// <summary>Queues the arrival's current place on the display, in the same transaction as the change that moved it.</summary>
    public static async Task EnqueueAsync(Outbox outbox, TriageDbContext db, ArrivalRef arrival, CancellationToken cancel)
    {
        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        await outbox.EnqueueAsync(new OutboxEvent(arrival.SiteId, Changes.DisplayType, "display", arrival.Id.ToString(),
            Changes.ForDisplay(arrival.Token, state.Status, state.CurrentZone)), cancel);
    }

    private static async Task<IResult> DisplayAsync(
        RequestSession session, RequestTransaction transaction, TriageDbContext db, IArrivals arrivals, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsDisplay)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "display_only", "For the paired waiting-room display");
        }

        var site = session.SiteId!.Value;
        // The version first: a change after it is replayed by catch-up, and a replay only sets a token's place again.
        long feedVersion;
        await using (var command = transaction.CreateCommand("select coalesce((select version from platform.feed_version where site_id = $1), 0)", site))
        {
            feedVersion = (long)(await command.ExecuteScalarAsync(cancel))!;
        }

        // Open states, and any state (closed included) of a recent arrival: an arrival with one is never "waiting for triage".
        var recent = await arrivals.ListSinceAsync(site, time.GetUtcNow() - WaitingForTriageWindow, cancel);
        var recentIds = recent.Select(a => a.Id).ToList();
        var states = await db.States.AsNoTracking().Where(s => s.SiteId == site && (s.Status != "closed" || recentIds.Contains(s.ArrivalId)))
            .ToDictionaryAsync(s => s.ArrivalId, cancel);
        var withState = await arrivals.ListAsync([.. states.Values.Where(s => s.Status != "closed").Select(s => s.ArrivalId)], cancel);
        var untriaged = recent.Where(a => !states.ContainsKey(a.Id));
        var shown = withState.Select(a => (a.ArrivedAt, Display: Changes.ForDisplay(a.Token, states[a.Id].Status, states[a.Id].CurrentZone)))
            .Concat(untriaged.Select(a => (a.ArrivedAt, Display: Changes.ForDisplay(a.Token, a.BroughtDeadFlag ? "awaiting_death_confirmation" : "waiting", null))))
            .OrderBy(s => s.ArrivedAt)
            .Select(s => s.Display)
            .ToList();
        return TypedResults.Ok(new
        {
            feedVersion,
            queues = new[] { null, "yellow", "green" }.Select(zone => new { zone, tokens = shown.Where(d => d.State == "waiting" && d.Zone == zone).Select(d => d.Token) }),
            withDoctor = shown.Where(d => d.State == "with_doctor").Select(d => d.Token),
        });
    }
}
