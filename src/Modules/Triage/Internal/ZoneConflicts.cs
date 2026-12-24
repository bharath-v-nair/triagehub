using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// Two people triaged one patient while apart (ADR 0037). By the normal rule the latest triage by clinical time sets the zone,
/// also when the nurse who wrote it could not know of the other one, so a Red written offline could disappear behind a Green.
/// Here such a pair keeps the more urgent zone on the board until a person has looked at the patient.
/// </summary>
internal static class ZoneConflicts
{
    public const string Kind = "zone_conflict";

    /// <summary>
    /// Decides whether <paramref name="triage"/> must not lower the board, and opens or ends the arrival's conflict. Call it under
    /// the arrival lock, before the triage is applied.
    /// </summary>
    /// <param name="apart">The triage was written without a connection, or on no known patient.</param>
    /// <param name="knownAt">Until when the device that wrote the triage had data from the server; never later than the triage.</param>
    /// <returns>True: keep the more urgent of the board's zone and this triage's.</returns>
    public static async Task<bool> HoldAsync(TriageDbContext db, SyncConflicts conflicts, TriageRecord triage, bool apart, DateTimeOffset knownAt, CancellationToken cancel)
    {
        var state = await db.States.FirstOrDefaultAsync(s => s.ArrivalId == triage.ArrivalId, cancel);
        if (state is not { LatestTriageId: { } latestId, CurrentZone: { } boardZone, CurrentZoneAt: { } boardAt })
        {
            return false;
        }

        var open = await conflicts.OpenZoneAsync(triage.SiteId, triage.ArrivalId, cancel);
        var latest = await db.Triages.AsNoTracking().FirstAsync(t => t.Id == latestId, cancel);
        var unseen = apart && latest.ReceivedAt > knownAt && (triage.DeviceId is null || latest.DeviceId != triage.DeviceId);
        if (unseen && open is null && WouldLower(triage, boardZone, boardAt))
        {
            await conflicts.RecordAsync(triage.SiteId, triage.ArrivalId, Kind, latest.Id.ToString(), triage.Id.ToString(),
                new { heldZone = MoreUrgent(boardZone, ZoneLowering.BoardZone(triage)) }, cancel);
            return true;
        }

        if (open is null)
        {
            return false;
        }

        // Written before the conflict was known, so it cannot be the look at the patient that the conflict asks for.
        if (unseen || triage.ClinicalAt < open.CreatedAt)
        {
            return true;
        }

        await conflicts.ResolveAsync(open.Id, triage.TriagedBy, "retriaged", null, new { retriageId = triage.Id }, cancel);
        return false;
    }

    public static string MoreUrgent(string first, string second) => ServerEvaluation.Rank(first) >= ServerEvaluation.Rank(second) ? first : second;

    /// <summary>The normal rule (latest by clinical time) would leave the less urgent of the two zones on the board.</summary>
    private static bool WouldLower(TriageRecord triage, string boardZone, DateTimeOffset boardAt)
    {
        var (mine, board) = (ServerEvaluation.Rank(ZoneLowering.BoardZone(triage)), ServerEvaluation.Rank(boardZone));
        return triage.ClinicalAt < boardAt ? mine > board : mine < board;
    }
}
