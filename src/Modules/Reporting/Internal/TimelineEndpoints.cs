using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// S10 patient timeline and audit trail (ADR 0042): one visit, event by event, and the audit rows of its records. For the doctor
/// (own site), the system admin and the clinical architect. Never the patient's name; opening it is in the audit log itself.
/// </summary>
internal static class TimelineEndpoints
{
    private const int MaxChanges = 500;

    // What the clinical architect gets of the triage form: numbers, codes and yes/no. A new field stays hidden until it is named here.
    private static readonly HashSet<string> CodedInputs =
    [
        "ageMonths", "pregnancy", "gestationWeeks", "gravida", "parity", "airway", "stridor", "burnBsaPercent", "fallStairs", "fallHeightMultiple", "respiratoryRate",
        "spo2", "systolicBp", "diastolicBp", "singleBreathCount", "cervicalSpine", "cervicalSpineInjury", "heartRate", "noPulse", "temperatureC", "temperatureUnit",
        "temperatureNotMeasured", "grbsMgDl", "knownDiabetic", "avpu", "gcs", "painScore", "fetalHeartRate", "complaints", "injuries", "mechanism",
    ];

    private const string FindRow = """
        select a.id from registration.arrival a join trial.site s on s.id = a.site_id
         where a.token_day = $2 and a.token = $3 and s.code = coalesce($1::text, s.code)
         limit 2
        """;

    // The zone is the board's: a Red lowered without a doctor, or held in a conflict, stays Red.
    private const string VisitRow = """
        select s.code, a.site_id, a.token, a.token_day, a.arrived_at, case when s2.current_zone in ('red', 'yellow', 'green') then s2.current_zone else t.confirmed_zone end, d.kind, e.kind
          from registration.arrival a join trial.site s on s.id = a.site_id
          left join lateral (select f.confirmed_zone from triage.triage f where f.site_id = a.site_id and f.arrival_id = a.id order by f.clinical_at desc, f.seq desc limit 1) t on true
          left join triage.arrival_state s2 on s2.arrival_id = a.id
          left join triage.disposition d on d.arrival_id = a.id
          left join triage.ed_exit e on e.arrival_id = a.id
         where a.id = $1
        """;

    // One row for each thing that a person recorded, with the record it stands in. The time is the clinical one; received_at says
    // when the server got it.
    private const string EventRows = """
        select at, received_at, kind, role, staff_id, facts::text, entity, entity_id from (
          select a.arrived_at as at, a.received_at, 'arrived' as kind, null::text as role, a.created_by as staff_id,
                 jsonb_build_object('mode', a.mode_of_arrival) as facts, 'registration.arrival' as entity, a.id as entity_id
            from registration.arrival a where a.id = $1
          union all
          select t.clinical_at, t.received_at, case when row_number() over (order by t.clinical_at, t.seq) = 1 then 'triaged' else 'retriaged' end, t.triaged_by_role, t.triaged_by,
                 jsonb_build_object('zone', t.confirmed_zone, 'rules', t.suggested_zone, 'server', t.server_zone, 'reason', t.override_reason_code,
                                    'offline', t.offline, 'flags', t.validation_flags, 'inputs', t.inputs, 'note', t.override_note, 'remark', t.remark,
                                    'missing', case when 'override_reason_missing' = any(t.validation_flags) then 'reason' when 'override_note_missing' = any(t.validation_flags) then 'note'
                                                    when t.override_reason_code is null and t.override_reason is not null then 'code' end),
                 'triage.triage', t.id
            from triage.triage t where t.arrival_id = $1
          union all
          select c.at, c.received_at, c.action, c.role, c.by_staff_id, '{}', 'triage.patient_call', c.id from triage.patient_call c where c.arrival_id = $1
          union all
          select c.performed_at, c.received_at, 'doctor_seen', c.entered_by_role, c.entered_by,
                 jsonb_build_object('applied', c.applied, 'amended', c.amends_id is not null, 'doctor', c.doctor_id), 'triage.doctor_contact', c.id
            from triage.doctor_contact c where c.arrival_id = $1
          union all
          select s.performed_at, s.received_at, 'assessed', 'Doctor', s.doctor_id, jsonb_build_object('amended', s.supersedes_id is not null), 'triage.doctor_assessment', s.id
            from triage.doctor_assessment s where s.arrival_id = $1
          union all
          select r.given_at, r.recorded_at, 'treated', null, r.recorded_by, jsonb_build_object('amended', r.amends_id is not null, 'givenBy', r.given_by), 'triage.treatment_entry', r.id
            from triage.treatment_entry r where r.arrival_id = $1
          union all
          select m.at, m.received_at, 'mlc_' || m.action, m.role, m.by_staff_id, '{}', 'triage.mlc_event', m.id from triage.mlc_event m where m.arrival_id = $1
          union all
          select d.at, d.received_at, 'decided', 'Doctor', d.doctor_id, jsonb_build_object('outcome', d.kind), 'triage.disposition', d.arrival_id
            from triage.disposition d where d.arrival_id = $1
          union all
          select e.at, e.received_at, 'left', e.recorded_by_role, e.recorded_by, jsonb_build_object('how', e.kind), 'triage.ed_exit', e.arrival_id
            from triage.ed_exit e where e.arrival_id = $1
          union all
          select c.created_at, c.created_at, 'conflict', null, null, jsonb_build_object('conflict', c.kind, 'held', c.payload ->> 'heldZone'), 'platform.sync_conflict', c.id
            from platform.sync_conflict c where (c.arrival_id = $1 or (c.kind = 'stub_merge' and c.payload ->> 'mergedInto' = $1::text))
          union all
          select c.resolved_at, c.resolved_at, 'conflict_resolved', null, c.resolved_by, jsonb_build_object('conflict', c.kind, 'outcome', c.outcome), 'platform.sync_conflict', c.id
            from platform.sync_conflict c where (c.arrival_id = $1 or (c.kind = 'stub_merge' and c.payload ->> 'mergedInto' = $1::text)) and c.resolved_at is not null) e
         order by at, received_at, kind
        """;

    private sealed record Event(DateTimeOffset At, DateTimeOffset ReceivedAt, string Kind, string? Role, Guid? StaffId, JsonObject Facts, string Entity, string EntityId);

    private sealed record Change(DateTimeOffset At, Guid? StaffId, string? Role, string Action, string Entity, string[] Fields, bool Intact);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/timeline", FindAsync);
        api.MapGet("/timeline/{arrivalId:guid}", OneAsync);
    }

    // A central session reads every hospital, so a role that the person has at one hospital gives nothing there.
    private static bool IsAdmin(RequestSession session) => session.IsCentral ? session.IsCentralAdmin : session.InRole("Admin");

    private static bool IsDoctor(RequestSession session) => !session.IsCentral && session.InRole("Doctor");

    private static IResult? Refusal(RequestSession session) =>
        IsAdmin(session) || IsDoctor(session) || (session.IsCentral && session.InRole("ClinicalArchitect"))
            ? null : Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The timeline is for the hospital's doctors, the system admin and the clinical architect");

    /// <summary>A token starts again each day at each site, so all three name one visit. A site role's own site is the only one it finds.</summary>
    private static async Task<IResult> FindAsync(string? site, DateOnly? day, string? token, RequestSession session, RequestTransaction transaction, AuditWriter audit, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        if (day is null || string.IsNullOrWhiteSpace(token) || (session.IsCentral && string.IsNullOrWhiteSpace(site)))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_search", "Give the hospital, the day and the token");
        }

        await using var command = transaction.CreateCommand(FindRow, string.IsNullOrWhiteSpace(site) ? null : site.Trim().ToUpperInvariant(), day, token.Trim());
        var found = await command.ExecuteScalarAsync(cancel);
        // Every search is in the log, also one that finds nothing (ADR 0011).
        await audit.WriteAsync([new AuditEntry("timeline.search", "timeline", $"{site} {day:yyyy-MM-dd} {token.Trim()}".Trim(), session.SiteId, null, null)], cancel);
        return found is Guid id
            ? TypedResults.Ok(new { arrivalId = id })
            : Problems.Result(StatusCodes.Status404NotFound, "not_found", "No visit with this token on this day");
    }

    private static async Task<IResult> OneAsync(Guid arrivalId, RequestSession session, RequestTransaction transaction, IStaffDirectory staff, AuditWriter audit, CancellationToken cancel)
    {
        if (Refusal(session) is { } refusal)
        {
            return refusal;
        }

        Guid siteId;
        JsonObject visit;
        await using (var command = transaction.CreateCommand(VisitRow, arrivalId))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            // Row-level security hides another site's visit: 404.
            if (!await reader.ReadAsync(cancel))
            {
                return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No visit with this id");
            }

            siteId = reader.GetGuid(1);
            visit = new()
            {
                ["siteCode"] = reader.GetString(0),
                ["token"] = reader.GetString(2),
                ["day"] = reader.GetFieldValue<DateOnly>(3).ToString("yyyy-MM-dd", null),
                ["arrivedAt"] = reader.GetFieldValue<DateTimeOffset>(4),
                ["zone"] = Text(reader, 5),
                ["outcome"] = Text(reader, 6),
                ["left"] = Text(reader, 7),
            };
        }

        var events = await EventsAsync(transaction, arrivalId, cancel);
        var changes = await ChangesAsync(transaction, arrivalId, events, cancel);

        // The architect asks what happened, not who did it (ADR 0041); an admin's work is not the patient's health.
        var clinical = IsDoctor(session) || session.InRole("ClinicalArchitect");
        var names = IsDoctor(session) || IsAdmin(session)
            ? await staff.DisplayNamesAsync(siteId, [.. events.Select(e => e.StaffId).Concat(events.SelectMany(e => People.Select(f => Person(e, f)))).Concat(changes.Select(c => c.StaffId)).OfType<Guid>().Distinct()], cancel)
            : new Dictionary<Guid, string>();
        await audit.WriteAsync([new AuditEntry("timeline.view", "registration.arrival", arrivalId.ToString(), siteId, null, null)], cancel);

        return TypedResults.Ok(new
        {
            visit,
            readings = clinical,
            events = events.Select(e =>
            {
                foreach (var field in People)
                {
                    var name = Name(Person(e, field));
                    e.Facts.Remove(field);
                    if (name is not null)
                    {
                        e.Facts[field] = name;
                    }
                }

                if (!clinical)
                {
                    e.Facts.Remove("inputs");
                    e.Facts.Remove("note");
                }

                if (!clinical || session.IsCentral)
                {
                    // Free text about the patient stays in the hospital; the readings are what the review needs.
                    e.Facts.Remove("remark");
                    if (e.Facts["inputs"] is JsonObject inputs)
                    {
                        foreach (var field in inputs.Select(i => i.Key).Except(CodedInputs).ToList())
                        {
                            inputs.Remove(field);
                        }
                    }
                }

                return new { at = e.At, receivedAt = e.ReceivedAt, kind = e.Kind, role = e.Role, person = Name(e.StaffId), facts = e.Facts };
            }),
            more = changes.Count > MaxChanges,
            changes = changes.Take(MaxChanges).Select(c => new { at = c.At, role = c.Role, person = Name(c.StaffId), action = c.Action, entity = c.Entity, fields = c.Fields, intact = c.Intact }),
        });

        string? Name(Guid? id) => id is { } known ? names.GetValueOrDefault(known) : null;
    }

    private static async Task<List<Event>> EventsAsync(RequestTransaction transaction, Guid arrivalId, CancellationToken cancel)
    {
        List<Event> events = [];
        await using var command = transaction.CreateCommand(EventRows, arrivalId);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            events.Add(new(reader.GetFieldValue<DateTimeOffset>(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetString(2), Text(reader, 3), Id(reader, 4),
                JsonSerializer.Deserialize<JsonObject>(reader.GetString(5))!, reader.GetString(6), reader.GetGuid(7).ToString()));
        }

        return events;
    }

    private static async Task<List<Change>> ChangesAsync(RequestTransaction transaction, Guid arrivalId, List<Event> events, CancellationToken cancel)
    {
        var id = arrivalId.ToString();
        List<(string, string)> summaries = [];
        await using (var find = transaction.CreateCommand("select id from integration.ehealth_visit_summary where arrival_id = $1", arrivalId))
        await using (var found = await find.ExecuteReaderAsync(cancel))
        {
            while (await found.ReadAsync(cancel))
            {
                summaries.Add(("integration.ehealth_visit_summary", found.GetGuid(0).ToString()));
            }
        }

        // Opening the assessments, the treatments or the MLC notes is logged with the visit's id, a change with the row's own.
        var asked = events.Select(e => (e.Entity, e.EntityId))
            .Concat([("triage.arrival_state", id), ("triage.previous_visit", id), ("integration.ehealth_visit_summary", id),
                ("triage.doctor_assessment", id), ("triage.treatment_entry", id), ("triage.mlc_event", id)]).Concat(summaries).Distinct().ToList();
        List<Change> changes = [];
        await using var command = transaction.CreateCommand("select at, actor_id, role, action, entity, fields, intact from audit.entity_rows($1, $2, $3)",
            asked.Select(a => a.Item1).ToArray(), asked.Select(a => a.Item2).ToArray(), MaxChanges + 1);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            changes.Add(new(reader.GetFieldValue<DateTimeOffset>(0), Id(reader, 1), Text(reader, 2), reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? [] : reader.GetFieldValue<string[]>(5), reader.GetBoolean(6)));
        }

        return changes;
    }

    private static readonly string[] People = ["doctor", "givenBy"];

    private static Guid? Person(Event e, string field) => Guid.TryParse(e.Facts[field]?.ToString(), out var id) ? id : null;

    private static string? Text(Npgsql.NpgsqlDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);

    private static Guid? Id(Npgsql.NpgsqlDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetGuid(i);
}
