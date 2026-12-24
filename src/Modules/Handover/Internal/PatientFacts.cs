using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>The sheet as read now: every open patient of the areas, and the open items of patients who have left.</summary>
internal sealed record Draft(IReadOnlyList<PatientSheet> Patients, IReadOnlyList<LeftItem> Left, string Fingerprint);

/// <summary>
/// Reads the records for the sheet, select only, in the request transaction under its site scope (ADR 0039, ADR 0044).
/// Who is open comes from the board's own list. Fail safe: a patient with no known zone is in every area.
/// </summary>
internal sealed class PatientFacts(RequestTransaction transaction, IOpenArrivals open, IArrivals arrivals, TimeProvider time)
{
    private static readonly string[] ZoneOrder = ["red", "yellow", "green", "black"];

    // Never a note that was amended: the later one replaces it.
    private const string Notes = """
        select n.arrival_id, n.performed_at, n.findings::text, n.provisional_diagnosis from triage.doctor_assessment n
         where n.site_id = $1 and n.arrival_id = any($2)
           and not exists (select 1 from triage.doctor_assessment l where l.supersedes_id = n.id)
         order by n.performed_at desc, n.id desc
        """;

    private const string Treatments = """
        select t.arrival_id, t.given_at, t.what, t.dose_route from triage.treatment_entry t
         where t.site_id = $1 and t.arrival_id = any($2)
           and not exists (select 1 from triage.treatment_entry l where l.amends_id = t.id)
         order by t.given_at desc, t.id desc
        """;

    private const string Triages = """
        select t.arrival_id, t.clinical_at, t.confirmed_zone, t.inputs::text, t.remark from triage.triage t
         where t.site_id = $1 and t.arrival_id = any($2) order by t.clinical_at desc, t.seq desc
        """;

    private const string Items = """
        select i.id, i.arrival_id, i.body, i.opened_at from handover.open_item i
         where i.site_id = $1 and not exists (select 1 from handover.item_closed c where c.item_id = i.id)
         order by i.opened_at, i.id
        """;

    public Task<Draft> ReadAsync(Guid siteId, IReadOnlyCollection<string> areas, CancellationToken cancel) =>
        ReadAsync(siteId, o => CareAreas.Shows(areas, CareAreas.OfZone(o.Zone)), cancel);

    /// <summary>One open patient of the site; null when the patient is not open here.</summary>
    public async Task<PatientSheet?> ReadOneAsync(Guid siteId, Guid arrivalId, CancellationToken cancel) =>
        (await ReadAsync(siteId, o => o.ArrivalId == arrivalId, cancel)).Patients.SingleOrDefault();

    private async Task<Draft> ReadAsync(Guid siteId, Func<OpenArrival, bool> show, CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        var all = await open.ListAsync(siteId, now, cancel);
        var shown = all.Where(show).ToList();
        Guid[] ids = [.. shown.Select(o => o.ArrivalId)];
        var items = await RowsAsync(Items, r => new CarriedItem(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3)), cancel, siteId);
        var cards = (await arrivals.ListCardsAsync(ids, cancel)).ToDictionary(c => c.Id);
        var triages = (await RowsAsync(Triages, r => (Id: r.GetGuid(0), Row: new TriageRow(r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), r.GetString(3), Text(r, 4))), cancel, siteId, ids)).ToLookup(r => r.Id, r => r.Row);
        var notes = (await RowsAsync(Notes, r => (Id: r.GetGuid(0), Row: new NoteRow(r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), Text(r, 3))), cancel, siteId, ids)).ToLookup(r => r.Id, r => r.Row);
        var treatments = (await RowsAsync(Treatments, r => (Id: r.GetGuid(0), Row: new TreatmentRow(r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), Text(r, 3))), cancel, siteId, ids)).ToLookup(r => r.Id, r => r.Row);

        // A missing card is a fault, not a patient to leave out in silence: the lookup throws and nobody approves a short list.
        var patients = shown
            .Select(o => Checklist.Build(o, cards[o.ArrivalId], new PatientRecords([.. triages[o.ArrivalId]], [.. notes[o.ArrivalId]], [.. treatments[o.ArrivalId]]),
                [.. items.Where(i => i.ArrivalId == o.ArrivalId)], now))
            .OrderBy(p => Array.IndexOf(ZoneOrder, p.Zone)) // no zone, or an unknown one, is -1: first
            .ThenBy(p => p.ArrivedAt).ThenBy(p => p.ArrivalId)
            .ToList();
        var here = all.Select(o => o.ArrivalId).ToHashSet();
        var gone = items.Where(i => !here.Contains(i.ArrivalId)).ToList();
        var goneCards = (await arrivals.ListCardsAsync([.. gone.Select(i => i.ArrivalId).Distinct()], cancel)).ToDictionary(c => c.Id);
        List<LeftItem> left = [.. gone.Select(i => new LeftItem(i.Id, i.ArrivalId, goneCards[i.ArrivalId].Token, goneCards[i.ArrivalId].DisplayName, i.Text, i.OpenedAt))];
        return new Draft(patients, left, Checklist.Fingerprint(patients, left));
    }

    private static string? Text(Npgsql.NpgsqlDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    private async Task<List<T>> RowsAsync<T>(string sql, Func<Npgsql.NpgsqlDataReader, T> read, CancellationToken cancel, params object?[] values)
    {
        await using var command = transaction.CreateCommand(sql, values);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancel))
        {
            rows.Add(read(reader));
        }

        return rows;
    }
}
