using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Board.Internal;

/// <summary>
/// The ED pulse on sign-in (docs/design/DESIGN.md §Sign-in): how many open arrivals wait for triage and how many are in each
/// zone at this device's site, with the longest wait of each group not yet seen by a doctor. Read with the device credential
/// alone, before anyone signs in, so it is counts and minutes only: never a token, name, complaint or id. Only an ED device
/// (triage tablet, registration desk, doctor workstation) reads it; a laptop (central team, often off the floor) and a paired
/// screen get none. Fail safe: every open arrival counts.
/// </summary>
internal static class PulseEndpoints
{
    private static readonly string[] EdDevices = ["tablet", "desk", "workstation"];
    private static readonly string[] Zones = ["red", "yellow", "green"];

    /// <summary>
    /// Not triaged is Waiting (an arrival with no signs of life included: it is open and has no zone yet). A body still in the ED
    /// (Black with a doctor's death decision, ADR 0015 B10) is counted apart, never as a patient (ADR 0027 §8). Fail safe: any other
    /// zone, Black without a death decision included, counts as Red, never dropped, so the pulse never shows an ED calmer than it is.
    /// </summary>
    internal static string Group(OpenArrival state) => state.Zone switch
    {
        null => "waiting",
        "black" when state.Decision?.Kind is "died_in_ed" or "brought_dead" => "deceased",
        var zone => Zones.Contains(zone) ? zone : "red",
    };

    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/pulse", ReadAsync).AllowEdDevice();

    private static async Task<IResult> ReadAsync(RequestSession session, IOpenArrivals open, IArrivals arrivals, TimeProvider time,
        CancellationToken cancel)
    {
        if (session.SiteId is not { } site || !EdDevices.Contains(session.DeviceKind))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "pulse_not_here", "For a registered ED device");
        }

        var now = time.GetUtcNow();
        var states = await open.ListAsync(site, now, cancel);
        var cards = (await arrivals.ListCardsAsync([.. states.Select(s => s.ArrivalId)], cancel)).ToDictionary(c => c.Id, c => c.ArrivedAt);
        var groups = states.ToLookup(Group);

        int Count(string group) => groups[group].Count();

        // Every open arrival counts; an arrival with no card (none in practice) still counts but has no wait to show.
        int? Longest(string group) => groups[group]
            .Where(s => s.Stage != "seen" && s.FirstDoctorAt is null && s.ResponsibleDoctorId is null && cards.ContainsKey(s.ArrivalId))
            .Select(s => (int?)Math.Max(0, (int)(now - cards[s.ArrivalId]).TotalMinutes))
            .Max();

        return TypedResults.Ok(new
        {
            waiting = Count("waiting"),
            red = Count("red"),
            yellow = Count("yellow"),
            green = Count("green"),
            deceased = Count("deceased"),
            longest = new { waiting = Longest("waiting"), red = Longest("red"), yellow = Longest("yellow"), green = Longest("green") },
        });
    }
}
