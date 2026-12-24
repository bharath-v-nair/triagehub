using System.Text.Json;
using System.Text.Json.Nodes;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>What the approver adds for one patient. The facts are the server's own; the browser never sends them.</summary>
internal sealed record PatientEntry(Guid ArrivalId, string? Note, IReadOnlyList<string>? NewItems, IReadOnlyList<Guid>? ClosedItems);

internal sealed record ApproveBody(string? Areas, string? Fingerprint, DateTimeOffset? PreparedAt, IReadOnlyList<PatientEntry>? Patients, IReadOnlyList<Guid>? ClosedLeft);

internal sealed record SheetRow(Guid Id, string[] Areas, DateTimeOffset ApprovedAt, string ApproverName, string Content);

/// <summary>Approved handovers and their open items: rows are added, never changed (ADR 0044 §6, §7).</summary>
internal sealed class HandoverStore(RequestTransaction transaction, AuditWriter audit, IIdGenerator ids, TimeProvider time)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>One approval at a time for a hospital, so two nurses never close or carry the same item twice.</summary>
    public async Task LockAsync(Guid siteId, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("select pg_advisory_xact_lock(hashtextextended('handover:' || $1::text, 0))", siteId);
        await command.ExecuteNonQueryAsync(cancel);
    }

    public async Task<Guid> SaveAsync(CommandAuthor author, string approver, string[] areas, DateTimeOffset preparedAt, Draft draft, ApproveBody body, CancellationToken cancel)
    {
        var (id, now) = (ids.NewId(), time.GetUtcNow());
        var entries = (body.Patients ?? []).ToDictionary(p => p.ArrivalId);
        // No name in the stored sheet: a name can be corrected later, so it is read when the sheet is opened.
        var content = JsonSerializer.Serialize(new
        {
            patients = draft.Patients.Select(p => new
            {
                p.ArrivalId,
                p.Token,
                p.AgeYears,
                p.Sex,
                p.Zone,
                p.ArrivedAt,
                p.Facts,
                p.Missing,
                p.ToDo,
                p.Carried,
                note = Trimmed(entries.GetValueOrDefault(p.ArrivalId)?.Note),
                newItems = Items(entries.GetValueOrDefault(p.ArrivalId)),
                closedItems = entries.GetValueOrDefault(p.ArrivalId)?.ClosedItems ?? [],
            }),
            left = draft.Left,
            closedLeft = body.ClosedLeft ?? [],
        }, Json);
        await ExecuteAsync("insert into handover.sheet (id, site_id, areas, prepared_at, approved_at, approved_by, approver_name, content) values ($1, $2, $3, $4, $5, $6, $7, $8)", cancel,
            id, author.SiteId, areas, preparedAt.ToUniversalTime(), now, author.StaffId, approver, new Npgsql.NpgsqlParameter { Value = content, NpgsqlDbType = NpgsqlDbType.Jsonb });

        var added = 0;
        foreach (var entry in entries.Values)
        {
            foreach (var text in Items(entry))
            {
                await ExecuteAsync("insert into handover.open_item (id, site_id, sheet_id, arrival_id, body, opened_at) values ($1, $2, $3, $4, $5, $6)", cancel,
                    ids.NewId(), author.SiteId, id, entry.ArrivalId, text, now);
                added++;
            }
        }

        Guid[] closed = [.. entries.Values.SelectMany(e => e.ClosedItems ?? []).Concat(body.ClosedLeft ?? [])];
        foreach (var item in closed)
        {
            await ExecuteAsync("insert into handover.item_closed (item_id, site_id, sheet_id, closed_at, closed_by) values ($1, $2, $3, $4, $5)", cancel, item, author.SiteId, id, now, author.StaffId);
        }

        // Counts and ids only: a note can hold anything.
        await audit.WriteAsync([new AuditEntry("handover.approved", "handover.sheet", id.ToString(), author.SiteId, null, new JsonObject
        {
            ["areas"] = string.Join(',', areas),
            ["patients"] = draft.Patients.Count,
            ["notes"] = entries.Values.Count(e => Trimmed(e.Note) is not null),
            ["itemsAdded"] = added,
            ["itemsClosed"] = closed.Length,
        })], cancel);
        return id;
    }

    public async Task<SheetRow?> LatestAsync(Guid siteId, string[] areas, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand(
            "select id, areas, approved_at, approver_name, content::text from handover.sheet where site_id = $1 and ('all' = any($2) or 'all' = any(areas) or areas @> $2) order by approved_at desc, id desc limit 1", siteId, areas);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel)
            ? new SheetRow(reader.GetGuid(0), reader.GetFieldValue<string[]>(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetString(3), reader.GetString(4))
            : null;
    }

    public static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string[] Items(PatientEntry? entry) => [.. (entry?.NewItems ?? []).Select(Trimmed).OfType<string>()];

    private async Task ExecuteAsync(string sql, CancellationToken cancel, params object?[] values)
    {
        await using var command = transaction.CreateCommand(sql, values);
        await command.ExecuteNonQueryAsync(cancel);
    }
}
