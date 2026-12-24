using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

/// <param name="Payload">What was in conflict; ids and clinical fields only.</param>
/// <param name="Note">Free text by the person who resolved it: shown on S19, never logged or audited.</param>
public sealed record SyncConflict(Guid Id, Guid SiteId, Guid ArrivalId, string Kind, string FirstRef, string SecondRef, JsonElement Payload, bool Open,
    DateTimeOffset CreatedAt, Guid? ResolvedBy, DateTimeOffset? ResolvedAt, string? Outcome, string? Note);

/// <summary>
/// The sync conflicts of a site (<c>platform.sync_conflict</c>), in the request transaction (ADR 0015 B7): what lost is kept
/// for a person, never merged automatically and never dropped. The sync screen (S19, ADR 0037) lists and resolves them.
/// </summary>
public sealed class SyncConflicts(RequestTransaction transaction, IIdGenerator ids, TimeProvider time)
{
    private const string Columns = "id, site_id, arrival_id, kind, first_ref, second_ref, payload, status, created_at, resolved_by, resolved_at, outcome, note";

    /// <param name="kind"><c>second_disposition</c>, <c>stub_merge</c> or <c>zone_conflict</c>.</param>
    /// <param name="payload">What lost, or the two sides; ids and clinical fields only, never names (N23).</param>
    public async Task<Guid> RecordAsync(Guid siteId, Guid arrivalId, string kind, string firstRef, string secondRef, object payload, CancellationToken cancellationToken)
    {
        var id = ids.NewId();
        await using var command = transaction.CreateCommand("""
            insert into platform.sync_conflict (id, site_id, arrival_id, kind, first_ref, second_ref, payload, status, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, 'open', $8)
            """,
            id, siteId, arrivalId, kind, firstRef, secondRef, Json(payload), time.GetUtcNow());
        await command.ExecuteNonQueryAsync(cancellationToken);
        return id;
    }

    /// <summary>The site's open conflicts, oldest first, then those resolved since <paramref name="resolvedFrom"/>, newest first.</summary>
    public Task<IReadOnlyList<SyncConflict>> ListAsync(Guid siteId, DateTimeOffset resolvedFrom, CancellationToken cancellationToken) => ReadAsync($"""
        select {Columns} from platform.sync_conflict where site_id = $1 and (status = 'open' or resolved_at >= $2)
         order by status, case when status = 'open' then created_at end, resolved_at desc limit 200
        """, cancellationToken, siteId, resolvedFrom);

    /// <summary>One conflict of the site, locked until the request ends; null when the site has none with this id.</summary>
    public async Task<SyncConflict?> LockAsync(Guid siteId, Guid id, CancellationToken cancellationToken) =>
        (await ReadAsync($"select {Columns} from platform.sync_conflict where site_id = $1 and id = $2 for update", cancellationToken, siteId, id)).SingleOrDefault();

    public async Task<SyncConflict?> OpenZoneAsync(Guid siteId, Guid arrivalId, CancellationToken cancellationToken) => (await ReadAsync(
        $"select {Columns} from platform.sync_conflict where site_id = $1 and arrival_id = $2 and kind = 'zone_conflict' and status = 'open' for update",
        cancellationToken, siteId, arrivalId)).SingleOrDefault();

    /// <summary>When a person last looked at the patient and kept the more urgent zone; null when nobody did.</summary>
    public async Task<DateTimeOffset?> LastLookAsync(Guid siteId, Guid arrivalId, CancellationToken cancellationToken)
    {
        await using var command = transaction.CreateCommand(
            "select max(resolved_at) from platform.sync_conflict where site_id = $1 and arrival_id = $2 and kind = 'zone_conflict' and outcome = 'kept_urgent'", siteId, arrivalId);
        return await command.ExecuteScalarAsync(cancellationToken) is DateTime at ? new DateTimeOffset(at, TimeSpan.Zero) : null;
    }

    /// <param name="staffId">Null when the system resolved it.</param>
    /// <param name="facts">Added to the payload, for example what a triage was linked to.</param>
    public async Task ResolveAsync(Guid id, Guid? staffId, string outcome, string? note, object? facts, CancellationToken cancellationToken)
    {
        await using var command = transaction.CreateCommand("""
            update platform.sync_conflict set status = 'resolved', resolved_by = $2, resolved_at = $3, outcome = $4, note = $5, payload = payload || $6 where id = $1
            """,
            id, (object?)staffId ?? DBNull.Value, time.GetUtcNow(), outcome, (object?)note ?? DBNull.Value, Json(facts ?? new { }));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<SyncConflict>> ReadAsync(string sql, CancellationToken cancellationToken, params object[] values)
    {
        var rows = new List<SyncConflict>();
        await using var command = transaction.CreateCommand(sql, values);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new SyncConflict(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                JsonElement.Parse(reader.GetString(6)), reader.GetString(7) == "open", reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetGuid(9), reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
                reader.IsDBNull(11) ? null : reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetString(12)));
        }

        return rows;
    }

    private static NpgsqlParameter Json(object value) => new() { Value = JsonSerializer.Serialize(value), NpgsqlDbType = NpgsqlDbType.Jsonb };
}
