using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Paper.Internal;

/// <param name="Status">entered, waiting (for the second entry), matched, differs or settled.</param>
/// <param name="Zone">The written zone, hidden while the form waits, like the day and the rules' zone: the second person must not see the first entry.</param>
internal sealed record FormRow(Guid Id, string FormNo, DateOnly? Day, string Status, string? Zone, string? RuleZone, string EnteredBy, DateTimeOffset EnteredAt, bool Mine);

internal sealed record EntryRow(string Kind, PaperValues Values, string? RuleZone, Guid? RuleVersionId, string[] Differs, string? Reason, Guid EnteredById, string EnteredBy, DateTimeOffset EnteredAt);

/// <summary>SQL over the paper tables, on the request's connection: row-level security keeps it to the caller's site.</summary>
internal sealed class PaperStore(RequestTransaction transaction)
{
    /// <summary>The first forms of a hospital are all entered twice: they show a misunderstanding early.</summary>
    public const int FirstForms = 10;

    /// <summary>After those, one form in this many, drawn at random.</summary>
    public const int OneIn = 10;

    public const int PageSize = 100;

    /// <param name="drawn">A random number below <see cref="OneIn"/>.</param>
    public static bool NeedsSecondEntry(long formsBefore, int drawn) => formsBefore < FirstForms || drawn == 0;

    /// <summary>One new form at a time per site: the count of forms decides about the second entry.</summary>
    public async Task<long> LockAndCountAsync(Guid siteId, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("select pg_advisory_xact_lock(hashtextextended('paper.form:' || $1::text, 0))", siteId);
        await command.ExecuteNonQueryAsync(cancel);
        await using var count = transaction.CreateCommand("select count(*) from paper.form where site_id = $1", siteId);
        return (long)(await count.ExecuteScalarAsync(cancel))!;
    }

    public async Task<bool> HasPhotoAsync(Guid callId, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("select exists (select 1 from paper.entry where photo_call_id = $1)", callId);
        return (bool)(await command.ExecuteScalarAsync(cancel))!;
    }

    public async Task<bool> HasNumberAsync(Guid siteId, string formNo, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("select exists (select 1 from paper.form where site_id = $1 and form_no = $2)", siteId, formNo);
        return (bool)(await command.ExecuteScalarAsync(cancel))!;
    }

    /// <summary>Another form of the site with an entry that says exactly the same, and whether that form still waits for its second entry.</summary>
    public async Task<(string FormNo, bool Waiting)?> SameContentAsync(Guid siteId, string hash, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("""
            select f.form_no, f.status = 'waiting' from paper.entry e join paper.current_form f on f.id = e.form_id
             where e.site_id = $1 and e.content_hash = $2 order by f.created_at limit 1
            """, siteId, hash);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel) ? (reader.GetString(0), reader.GetBoolean(1)) : null;
    }

    /// <summary>False when the site has a form with this number.</summary>
    public async Task<bool> AddFormAsync(Guid id, Guid siteId, string formNo, bool secondEntryDue, DateTimeOffset now, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("""
            insert into paper.form (id, site_id, form_no, second_entry_due, created_at) values ($1, $2, $3, $4, $5) on conflict (site_id, form_no) do nothing
            """, id, siteId, formNo, secondEntryDue, now);
        return await command.ExecuteNonQueryAsync(cancel) == 1;
    }

    /// <summary>False when the form already has an entry of this kind.</summary>
    public async Task<bool> AddEntryAsync(Guid formId, Guid siteId, string kind, PaperValues values, RuleResult rules, string[] differs, string? reason,
        Guid staffId, string staffName, DateTimeOffset now, CancellationToken cancel, Guid? photoCallId = null)
    {
        await using var command = transaction.CreateCommand("""
            insert into paper.entry (form_id, kind, site_id, day, content, content_hash, rule_zone, rule_version_id, rule_missing, differs, reason, entered_by, entered_by_name, entered_at, photo_call_id)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15) on conflict (form_id, kind) do nothing
            """, formId, kind, siteId, values.Day!.Value, new NpgsqlParameter { Value = values.ToJson(), NpgsqlDbType = NpgsqlDbType.Jsonb }, values.Hash(),
            Null(rules.Zone, NpgsqlDbType.Text), Null(rules.VersionId, NpgsqlDbType.Uuid), rules.Missing.ToArray(), differs, Null(reason, NpgsqlDbType.Text), staffId, staffName, now,
            Null(photoCallId, NpgsqlDbType.Uuid));
        return await command.ExecuteNonQueryAsync(cancel) == 1;
    }

    public async Task<Dictionary<string, long>> CountsAsync(CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("select status, count(*) from paper.current_form group by status");
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var counts = new Dictionary<string, long>();
        while (await reader.ReadAsync(cancel))
        {
            counts[reader.GetString(0)] = reader.GetInt64(1);
        }

        return counts;
    }

    public async Task<List<FormRow>> ListAsync(string? status, string? formNo, Guid staffId, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand($"""
            select id, form_no, case when status <> 'waiting' then day end, status, case when status <> 'waiting' then content ->> 'zone' end, case when status <> 'waiting' then rule_zone end,
                   entered_by_name, entered_at, entered_by = $3
              from paper.current_form
             where ($1::text is null or status = $1) and ($2::text is null or starts_with(form_no, $2))
             order by entered_at desc, id desc limit {PageSize}
            """, Null(status, NpgsqlDbType.Text), Null(formNo, NpgsqlDbType.Text), staffId);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var rows = new List<FormRow>();
        while (await reader.ReadAsync(cancel))
        {
            rows.Add(new(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetFieldValue<DateOnly>(2), reader.GetString(3), Text(reader, 4), Text(reader, 5),
                reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7), reader.GetBoolean(8)));
        }

        return rows;
    }

    /// <summary>The form with its entries, the first one first; null when the site has no such form.</summary>
    public async Task<(string FormNo, string Status, List<EntryRow> Entries)?> FindAsync(Guid id, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("""
            select f.form_no, f.status, e.kind, e.content::text, e.rule_zone, e.differs, e.reason, e.entered_by, e.entered_by_name, e.entered_at, e.rule_version_id
              from paper.current_form f join paper.entry e on e.form_id = f.id where f.id = $1 order by e.entered_at, e.kind
            """, id);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        (string, string, List<EntryRow>)? found = null;
        while (await reader.ReadAsync(cancel))
        {
            found ??= (reader.GetString(0), reader.GetString(1), []);
            found.Value.Item3.Add(new(reader.GetString(2), PaperValues.FromJson(reader.GetString(3)), Text(reader, 4), reader.IsDBNull(10) ? null : reader.GetGuid(10), reader.GetFieldValue<string[]>(5), Text(reader, 6),
                reader.GetGuid(7), reader.GetString(8), reader.GetFieldValue<DateTimeOffset>(9)));
        }

        return found;
    }

    private static string? Text(NpgsqlDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);

    private static NpgsqlParameter Null(object? value, NpgsqlDbType type) => new() { Value = value ?? DBNull.Value, NpgsqlDbType = type };
}
