using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// The late half of the token-linked stub merge (ADR 0015 B4). When a stub triage reached the server before the desk's
/// arrival, it was kept under the stub id with an open <c>stub_merge</c> conflict. When an arrival with the same site,
/// IST day and token is registered, this handler (run by the outbox dispatcher, system scope) appends a linked copy of
/// each such triage to the arrival, so it gets its zone and re-triage due time, and resolves the conflict. Triages stay
/// append-only: the stub's own row is kept as it is.
/// </summary>
internal sealed class StubMergeHandler(TriageDbContext db, IArrivals arrivals, IRuleVersions versions, IIdGenerator ids, TimeProvider time, Outbox outbox) : IOutboxHandler
{
    public async Task HandleAsync(OutboxMessage message, RequestTransaction transaction, CancellationToken cancellationToken)
    {
        if (message.Type != "ArrivalRegistered" || await arrivals.FindAsync(Guid.Parse(message.EntityId), cancellationToken) is not { } arrival)
        {
            return;
        }

        var stubs = new List<(Guid ConflictId, Guid TriageId)>();
        await using (var command = transaction.CreateCommand("""
            select c.id, t.id
              from platform.sync_conflict c
              join triage.triage t on t.id::text = c.second_ref and t.site_id = c.site_id
             where c.site_id = $1 and c.kind = 'stub_merge' and c.status = 'open' and c.first_ref = $2
               and (t.clinical_at at time zone 'Asia/Kolkata')::date = $3
             order by t.clinical_at
             for update of c
            """, arrival.SiteId, arrival.Token, arrival.TokenDay))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                stubs.Add((reader.GetGuid(0), reader.GetGuid(1)));
            }
        }

        if (stubs.Count == 0)
        {
            return;
        }

        await TriageEndpoints.LockAsync(transaction, arrival.Id, cancellationToken);
        var now = time.GetUtcNow();
        var disposed = await db.Dispositions.AnyAsync(d => d.ArrivalId == arrival.Id, cancellationToken);
        var seq = await db.Triages.Where(t => t.ArrivalId == arrival.Id && t.SiteId == arrival.SiteId).Select(t => (int?)t.Seq).MaxAsync(cancellationToken) ?? 0;
        foreach (var (conflictId, triageId) in stubs)
        {
            var stub = await db.Triages.AsNoTracking().FirstAsync(t => t.Id == triageId, cancellationToken);
            var merged = new TriageRecord
            {
                Id = ids.NewId(),
                ArrivalId = arrival.Id,
                SiteId = arrival.SiteId,
                Seq = ++seq,
                PerformedAt = stub.PerformedAt,
                ClinicalAt = stub.ClinicalAt,
                ReceivedAt = stub.ReceivedAt,
                TriagedBy = stub.TriagedBy,
                TriagedByRole = stub.TriagedByRole,
                EditorId = stub.EditorId,
                RuleVersionId = stub.RuleVersionId,
                Inputs = stub.Inputs,
                ValidationFlags = [.. stub.ValidationFlags.Where(f => f != "stub_unmatched"), "stub_merged_late", .. disposed ? ["after_disposition"] : Array.Empty<string>()],
                SuggestedZone = stub.SuggestedZone,
                FiredRules = stub.FiredRules,
                ConfirmedZone = stub.ConfirmedZone,
                OverrideReason = stub.OverrideReason,
                OverrideReasonCode = stub.OverrideReasonCode,
                OverrideNote = stub.OverrideNote,
                ServerZone = stub.ServerZone,
                ServerRuleVersionId = stub.ServerRuleVersionId,
                ServerResult = stub.ServerResult,
                MismatchFlag = stub.MismatchFlag,
                Offline = stub.Offline,
                StubArrivalId = stub.ArrivalId,
                Signature = stub.Signature,
            };
            db.Triages.Add(merged);
            if (!disposed)
            {
                var minutes = (stub.ServerRuleVersionId is { } versionId ? await versions.FindAsync(versionId, cancellationToken) : null)?.RetriageMinutes
                    ?? new Dictionary<string, int>();
                await TriageEndpoints.ApplyAsync(db, arrival, merged, stub.ServerZone, minutes, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            await using (var resolve = transaction.CreateCommand(
                "update platform.sync_conflict set status = 'resolved', resolved_at = $2, payload = payload || $3::jsonb where id = $1",
                conflictId, now, JsonSerializer.Serialize(new { mergedInto = arrival.Id, mergedTriageId = merged.Id })))
            {
                await resolve.ExecuteNonQueryAsync(cancellationToken);
            }

            await outbox.EnqueueAsync(new OutboxEvent(arrival.SiteId, "StubMerged", "arrival", arrival.Id.ToString(),
                new { arrivalId = arrival.Id, stubArrivalId = stub.ArrivalId, triageId = merged.Id, zone = ZoneLowering.BoardZone(merged) }), cancellationToken);
            await DisplayEndpoints.EnqueueAsync(outbox, db, arrival, cancellationToken);
        }
    }
}
