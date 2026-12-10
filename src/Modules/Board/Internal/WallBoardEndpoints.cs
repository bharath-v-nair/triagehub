using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Board.Internal;

/// <summary>
/// The staff wall board (ADR 0019 §10): a paired TV at the nurses' station, read from across the room. A display-safe projection
/// of the same open arrivals as <c>GET /board</c>: token, zone, wait, re-triage timer, stage and status, "With" (the doctor's own
/// name) and the rules' zone when more urgent than the zone given. Never a patient's name, age, sex, complaint, alert reasons
/// or ids (crowded EDs, relatives nearby; DPDP). Only a paired wall board reads it; live updates come as a version-only
/// <c>wallChanged</c> nudge, after which the screen reads this again. Fail safe as the board: every open arrival is listed.
/// </summary>
internal static class WallBoardEndpoints
{
    private static readonly Dictionary<string, int> ZoneRank = new() { ["red"] = 1, ["yellow"] = 2, ["green"] = 3, ["black"] = 4 };

    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/wall-board", ReadAsync).AllowDisplay();

    private static async Task<IResult> ReadAsync(RequestSession session, RequestTransaction transaction, IOpenArrivals open, IArrivals arrivals,
        IStaffDirectory staff, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsWallBoard)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "wall_board_only", "For a paired staff wall board");
        }

        var site = session.SiteId!.Value;
        long feedVersion;
        await using (var command = transaction.CreateCommand("select coalesce((select version from platform.feed_version where site_id = $1), 0)", site))
        {
            feedVersion = (long)(await command.ExecuteScalarAsync(cancel))!;
        }

        var now = time.GetUtcNow();
        var states = await open.ListAsync(site, now, cancel);
        var cards = (await arrivals.ListCardsAsync([.. states.Select(s => s.ArrivalId)], cancel)).ToDictionary(c => c.Id);
        var doctors = await staff.DisplayNamesAsync(site, [.. states.Select(s => s.ResponsibleDoctorId).OfType<Guid>().Distinct()], cancel);
        var items = states
            .Select(s => (State: s, Card: cards.GetValueOrDefault(s.ArrivalId)))
            .OrderBy(i => i.Card?.ArrivedAt ?? DateTimeOffset.MinValue)
            .Select(i => new
            {
                token = i.Card?.Token ?? "",
                zone = i.State.Zone,
                arrivedAt = i.Card?.ArrivedAt,
                waitingMinutes = i.Card is { } card ? Math.Max(0, (int)(now - card.ArrivedAt).TotalMinutes) : 0,
                timerState = i.State.TimerState,
                nextRetriageDueAt = i.State.RetriageDueAt,
                stage = i.State.Stage,
                status = i.State.Status,
                // A doctor the site cannot name is still a doctor: the patient has been taken either way.
                withDoctor = i.State.ResponsibleDoctorId is { } doctor ? doctors.GetValueOrDefault(doctor, "Doctor") : null,
                rulesZone = MoreUrgent(i.State.Zone, i.State.Alert?.ServerZone),
                // The latest triage raised an alert (ADR 0018): a flag only, never its reasons, so the TV keeps it in
                // "Needs doctor now" and never behind "+N more", as the doctor's board does.
                alert = i.State.Alert is not null,
                // Decided, not yet left (ADR 0025 §7), from across the room: "admitted" (waiting for a bed) or "other", never the kind itself.
                decision = i.State.Decision is { } decision ? (decision.Kind is "admitted_ward" or "admitted_icu" ? "admitted" : "other") : null,
                decidedAt = i.State.Decision?.At,
            });
        return TypedResults.Ok(new { feedVersion, items });
    }

    /// <summary>The rules' zone when more urgent than the zone given (ADR 0019 §5); a missing zone counts as least urgent.</summary>
    private static string? MoreUrgent(string? zone, string? rules) =>
        rules is not null && ZoneRank.TryGetValue(rules, out var r) && r < (zone is not null && ZoneRank.TryGetValue(zone, out var z) ? z : int.MaxValue) ? rules : null;
}
