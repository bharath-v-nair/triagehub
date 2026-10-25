using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.BuildingBlocks.Auditing;

/// <summary>One audit row: a change to a row (insert, update, delete) or an access (view, search, export, …).</summary>
/// <param name="SiteId">The row's site; when null, the request's site scope.</param>
public sealed record AuditEntry(string Action, string Entity, string? EntityId, Guid? SiteId, JsonObject? Before, JsonObject? After);

/// <summary>
/// Inserts audit rows on the request connection, in the request transaction (ADR 0011), with the actor from
/// <see cref="RequestActor"/>, a UUIDv7 id and the time from the injected clock. The database sets each row's SHA-256
/// (<c>audit.row_hash</c>, by trigger), so the writer cannot forge it. Insert only: the runtime roles cannot read,
/// change or delete audit rows.
/// </summary>
public sealed class AuditWriter(RequestTransaction transaction, RequestActor actor, IIdGenerator ids, TimeProvider time)
{
    public async Task WriteAsync(IReadOnlyCollection<AuditEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        await using var batch = new NpgsqlBatch(transaction.Connection, transaction.Transaction);
        foreach (var entry in entries)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("""
                insert into audit.audit_log (id, at, actor_id, role, site_id, device_id, action, entity, entity_id, before, after)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
                """)
            {
                Parameters =
                {
                    new() { Value = ids.NewId() },
                    new() { Value = time.GetUtcNow() },
                    new() { Value = (object?)actor.StaffId ?? DBNull.Value },
                    new() { Value = (object?)actor.Role ?? DBNull.Value },
                    new() { Value = (object?)(entry.SiteId ?? transaction.Scope?.SiteId) ?? DBNull.Value },
                    new() { Value = (object?)actor.DeviceId ?? DBNull.Value },
                    new() { Value = entry.Action },
                    new() { Value = entry.Entity },
                    new() { Value = (object?)entry.EntityId ?? DBNull.Value },
                    new() { Value = (object?)entry.Before?.ToJsonString() ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Jsonb },
                    new() { Value = (object?)entry.After?.ToJsonString() ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Jsonb },
                },
            });
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }
}
