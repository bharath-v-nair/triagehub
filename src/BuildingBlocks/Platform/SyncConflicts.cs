using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Stores a sync conflict in <c>platform.sync_conflict</c>, in the request transaction (ADR 0015 B7): the command that
/// lost is kept for review, never merged automatically and never dropped. The resolution screen (S19) is Phase 3.
/// </summary>
public sealed class SyncConflicts(RequestTransaction transaction, IIdGenerator ids, TimeProvider time)
{
    /// <param name="kind"><c>second_disposition</c>, <c>uhid_clash</c> or <c>stub_merge</c>.</param>
    /// <param name="payload">The losing command; ids and clinical fields only, never names (N23).</param>
    public async Task<Guid> RecordAsync(Guid siteId, Guid arrivalId, string kind, string firstRef, string secondRef, object payload, CancellationToken cancellationToken)
    {
        var id = ids.NewId();
        await using var command = transaction.CreateCommand("""
            insert into platform.sync_conflict (id, site_id, arrival_id, kind, first_ref, second_ref, payload, status, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, 'open', $8)
            """,
            id, siteId, arrivalId, kind, firstRef, secondRef,
            new NpgsqlParameter { Value = JsonSerializer.Serialize(payload), NpgsqlDbType = NpgsqlDbType.Jsonb }, time.GetUtcNow());
        await command.ExecuteNonQueryAsync(cancellationToken);
        return id;
    }
}
