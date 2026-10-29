using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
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

    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/board", BoardAsync);

    private static async Task<IResult> BoardAsync(string? zone, HttpContext http, ICommandAuthor authors, RequestTransaction transaction,
        IOpenArrivals open, IArrivals arrivals, TimeProvider time, CancellationToken cancel)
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
                arrivedAt = i.Card?.ArrivedAt,
                waitingMinutes = i.Card is { } card ? Math.Max(0, (int)(now - card.ArrivedAt).TotalMinutes) : 0,
                timerState = i.State.TimerState,
                stage = i.State.Stage,
                version = i.Card?.Version ?? 0,
                alert = i.State.Alert is { } alert ? new { alert.TriageId, alert.Reasons, alert.ConfirmedZone, alert.ServerZone } : null,
            });
        return TypedResults.Ok(new { feedVersion, items });
    }

    /// <summary>0 = not triaged or unknown: most urgent, never least (CONTRIBUTING.md fail safe).</summary>
    private static int Rank(string? zone) => zone is not null && ZoneRank.TryGetValue(zone, out var rank) ? rank : 0;
}
