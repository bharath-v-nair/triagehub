using System.Globalization;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// What a device says about itself on every call (S7 live ops, N33, ADR 0015 B6): <c>X-Sync-Backlog</c> = commands saved on the
/// device and not yet accepted by the server, <c>X-Sync-Oldest-Age</c> = seconds since the oldest of them was saved (an age, not a
/// time, so a wrong device clock does not move it), <c>X-Storage-Persisted</c> = 1 or 0. A value that is not a number is ignored (the
/// last good report stands); one above the limit is clamped to it, never dropped (fail safe: a huge backlog must not read as 0); a
/// backlog without a readable age counts from the first report of it, so the alert is never hidden.
/// </summary>
internal sealed record SyncReport(int? Backlog, int? OldestAgeSeconds, bool? StoragePersisted)
{
    public const int MaxBacklog = 100_000;
    private const int MaxAgeSeconds = 30 * 24 * 3600;

    public static SyncReport? Read(IHeaderDictionary headers)
    {
        var backlog = Number(headers["X-Sync-Backlog"], MaxBacklog);
        var age = backlog > 0 ? Number(headers["X-Sync-Oldest-Age"], MaxAgeSeconds) : null;
        bool? storage = headers["X-Storage-Persisted"].ToString() switch { "1" => true, "0" => false, _ => null };
        return backlog is null && storage is null ? null : new SyncReport(backlog, age, storage);
    }

    /// <summary>
    /// Last seen at most once a minute; a report whenever the backlog changes, else at most once a minute. The device row is written
    /// by the system role in the device check's own transaction, outside the audit log (operational state, no patient data).
    /// </summary>
    public static async Task SaveAsync(RequestTransaction tx, Guid deviceId, SyncReport? report, DateTimeOffset now, CancellationToken cancel)
    {
        var throttle = now.AddMinutes(-1);
        DateTimeOffset? reportedOldest = report?.OldestAgeSeconds is { } age ? now.AddSeconds(-age) : null;
        await using var command = tx.CreateCommand(
            """
            update identity.device set
              last_seen_at = case when last_seen_at is null or last_seen_at < $3 then $1 else last_seen_at end,
              sync_oldest_at = case
                when $4 is null then sync_oldest_at
                when $4 = 0 then null
                when $5 is not null then $5
                when coalesce(sync_backlog, 0) > 0 and sync_oldest_at is not null then sync_oldest_at
                else $1 end,
              sync_backlog = coalesce($4, sync_backlog),
              sync_reported_at = case when $4 is null then sync_reported_at else $1 end,
              storage_persisted = coalesce($6, storage_persisted)
            where id = $2
              and (last_seen_at is null or last_seen_at < $3
                or ($4 is not null and (sync_backlog is distinct from $4 or sync_reported_at is null or sync_reported_at < $3))
                or ($6 is not null and storage_persisted is distinct from $6))
            """,
            now, deviceId, throttle,
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)report?.Backlog ?? DBNull.Value },
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)reportedOldest ?? DBNull.Value },
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = (object?)report?.StoragePersisted ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancel);
    }

    private static int? Number(string? text, int max) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? (int)Math.Min(value, max)
        : !string.IsNullOrEmpty(text) && text.All(char.IsAsciiDigit) ? max
        : null;
}
