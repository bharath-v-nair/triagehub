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
/// S5 zone board (LLD §6, ADR 0018): every open arrival of the caller's site with zone, timers, stage and the latest
/// triage's alert, so a workstation that opens the board after a <c>TriageAlert</c> still shows it. Fail safe: no open
/// arrival is left out; no zone (not triaged) or a zone this server does not know sorts first and stays in every zone filter.
/// </summary>
internal static class BoardEndpoints
{
    private static readonly string[] Readers = ["Nurse", "Doctor"];

    private static readonly Dictionary<string, int> ZoneRank = new() { ["red"] = 1, ["yellow"] = 2, ["green"] = 3, ["black"] = 4 };

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/board", BoardAsync);
        api.MapGet("/board/attention", AttentionAsync);
    }

    /// <summary>
    /// The cross-area banner (ADR 0020 §2, hazard H26): open arrivals outside the areas on screen (<paramref name="areas"/>, else the
    /// device's care-area setting) that are Red and not yet seen by a doctor, or whose re-triage is critical. Whatever the filter,
    /// every device shows it. Tokens and zones only, no names.
    /// </summary>
    private static async Task<IResult> AttentionAsync(string? areas, HttpContext http, ICommandAuthor authors, RequestSession session,
        IOpenArrivals open, IArrivals arrivals, TimeProvider time, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Readers))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Nurses and doctors only");
        }

        if ((areas is null ? [.. session.DeviceCareAreas] : CareAreas.Parse(areas)) is not { } filter)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_care_area", "areas is all, or one or more of triage_desk, red, yellow, green");
        }

        var attention = (await open.ListAsync(author.SiteId, time.GetUtcNow(), cancel))
            .Select(s => (State: s, Area: CareAreas.OfZone(s.Zone), Reasons: Reasons(s)))
            .Where(a => a.Reasons.Length > 0 && !CareAreas.Shows(filter, a.Area))
            .ToList();
        var tokens = (await arrivals.ListCardsAsync([.. attention.Select(a => a.State.ArrivalId)], cancel)).ToDictionary(c => c.Id, c => c.Token);
        return TypedResults.Ok(new
        {
            areas = filter,
            count = attention.Count,
            items = attention.OrderBy(a => Rank(a.State.Zone)).Select(a => new
            {
                arrivalId = a.State.ArrivalId,
                token = tokens.GetValueOrDefault(a.State.ArrivalId, ""),
                zone = a.State.Zone,
                careArea = a.Area,
                timerState = a.State.TimerState,
                reasons = a.Reasons,
            }),
        });
    }

    private static string[] Reasons(OpenArrival s) =>
        [.. new[] { s.Zone == "red" && s.FirstDoctorAt is null ? "red_not_seen" : null, s.TimerState == "critical" ? "retriage_critical" : null }.OfType<string>()];

    private static async Task<IResult> BoardAsync(string? zone, HttpContext http, ICommandAuthor authors, RequestTransaction transaction,
        IOpenArrivals open, IArrivals arrivals, IStaffDirectory staff, TimeProvider time, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Readers))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Nurses and doctors only");
        }

        if (zone is not null && !ZoneRank.ContainsKey(zone))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_zone", "zone is red, yellow, green or black");
        }

        // The version first: a change after it is replayed by catch-up, and a replay only reloads the board.
        long feedVersion;
        await using (var command = transaction.CreateCommand("select coalesce((select version from platform.feed_version where site_id = $1), 0)", author.SiteId))
        {
            feedVersion = (long)(await command.ExecuteScalarAsync(cancel))!;
        }

        var now = time.GetUtcNow();
        var states = await open.ListAsync(author.SiteId, now, cancel);
        var cards = (await arrivals.ListCardsAsync([.. states.Select(s => s.ArrivalId)], cancel)).ToDictionary(c => c.Id);
        var triagers = await staff.DisplayNamesAsync(author.SiteId,
            [.. states.Select(s => s.TriagedBy).Concat(states.Select(s => s.Decision?.DoctorId)).OfType<Guid>().Distinct()], cancel);
        var items = states
            .Where(s => zone is null || s.Zone == zone || Rank(s.Zone) == 0)
            .Select(s => (State: s, Card: cards.GetValueOrDefault(s.ArrivalId)))
            .OrderBy(i => Rank(i.State.Zone))
            .ThenBy(i => i.Card?.ArrivedAt ?? DateTimeOffset.MinValue)
            .Select(i => new
            {
                arrivalId = i.State.ArrivalId,
                token = i.Card?.Token ?? "",
                displayName = i.Card?.DisplayName ?? "",
                ageYears = i.Card?.AgeYears,
                sex = i.Card?.Sex ?? "",
                mainComplaint = i.State.MainComplaint,
                zone = i.State.Zone,
                careArea = CareAreas.OfZone(i.State.Zone),
                responsibleDoctorId = i.State.ResponsibleDoctorId,
                // "Triaged by Dr X / Nurse Y" (ADR 0022): the latest triage's author; null before the first triage.
                triagedByName = i.State.TriagedBy is { } by ? triagers.GetValueOrDefault(by) : null,
                triagedByRole = i.State.TriagedByRole,
                arrivedAt = i.Card?.ArrivedAt,
                waitingMinutes = i.Card is { } card ? Math.Max(0, (int)(now - card.ArrivedAt).TotalMinutes) : 0,
                timerState = i.State.TimerState,
                nextRetriageDueAt = i.State.RetriageDueAt,
                stage = i.State.Stage,
                status = i.State.Status,
                version = i.Card?.Version ?? 0,
                // A recorded death carries no alert (ADR 0027 §8): a body needs no doctor now.
                alert = i.State.Alert is { } alert && !DeathDecision(i.State) ? new { alert.TriageId, alert.Reasons, alert.ConfirmedZone, alert.ServerZone } : null,
                // Decided, not yet left the ED (ADR 0025 §7): the decision and its time; the row stays in its zone with its timer.
                // "Reported by Dr X" (ADR 0027 §6): the deciding doctor's name; the paper register stays the legal record.
                decision = i.State.Decision is { } decision
                    ? new { decision.Kind, decision.At, doctorName = decision.DoctorId is { } doctor ? triagers.GetValueOrDefault(doctor) : null }
                    : null,
                // The MLC badge (ADR 0027 §5): possible or confirmed; null when never raised or cleared.
                mlc = i.State.MlcStatus is "possible" or "confirmed" ? i.State.MlcStatus : null,
                // Calls and the hall-check prompt (ADR 0026): the row stays in its zone with its timer until a nurse confirms.
                calls = i.State.Calls,
                lastCalledAt = i.State.LastCalledAt,
                presumedLeft = i.State.PresumedLeft,
                // A treatment alone sets first doctor contact with no doctor named: the board must still count the patient as seen.
                firstDoctorAt = i.State.FirstDoctorAt,
            });
        return TypedResults.Ok(new { feedVersion, items });
    }

    /// <summary>A body still in the ED: Black from a doctor's death decision (ADR 0015 B10, ADR 0027 §8). Black alone is not enough.</summary>
    internal static bool DeathDecision(OpenArrival s) => s.Zone == "black" && s.Decision?.Kind is "died_in_ed" or "brought_dead";

    /// <summary>0 = not triaged or unknown: most urgent, never least (CONTRIBUTING.md fail safe).</summary>

    private static int Rank(string? zone) => zone is not null && ZoneRank.TryGetValue(zone, out var rank) ? rank : 0;
}
