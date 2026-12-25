using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Synthetic;

/// <summary>
/// Writes arrivals as SQL for the system role, like the development seed. Tokens come from the site's real token counter,
/// so loaded and replayed arrivals never clash with live registrations; every row is <c>is_synthetic</c> (review S16).
/// Re-running the same file adds nothing: rows keep their generated ids and are skipped when present.
/// </summary>
public static class SqlWriter
{
    public const string Begin = "begin;\nselect set_config('app.scope', 'system', true);\n";

    public const string Commit = "commit;\n";

    /// <summary>The arrival in its final state: patient, arrival, triage, derived state and disposition. With
    /// <paramref name="events"/>, written event by event with the outbox rows, so the change feed that drives the boards
    /// and displays has them too (the live-window profiles; the 2-year datasets skip the feed). A stay still open at
    /// <paramref name="asOf"/> names a doctor of the shift on duty then.</summary>
    /// <param name="lateShare">Without events: also write the re-triages, this share of them late. Null: only the first triage.</param>
    public static void Load(StringBuilder sql, SyntheticArrival a, bool events, DateTimeOffset asOf, double? lateShare = null)
    {
        if (events)
        {
            foreach (var e in Replay.Events(a, asOf))
            {
                Event(sql, e);
            }

            return;
        }

        Register(sql, a);
        foreach (var earlier in a.SupersededTriages)
        {
            Triage(sql, a, earlier);
        }

        if (a.Triage is { } t)
        {
            Triage(sql, a, t);
        }

        foreach (var next in lateShare is { } late ? Replay.Retriages(a, asOf, late) : [])
        {
            Triage(sql, a, next);
            a = a with { Triage = next };
        }

        if (a.Disposition is { } d)
        {
            Disposition(sql, a, d);
        }

        State(sql, a, a.Disposition?.At ?? asOf);
    }

    /// <summary>One replay event: the rows that change at that moment plus the outbox events the API would raise, so the
    /// dispatcher pushes them to boards and displays as live changes.</summary>
    public static void Event(StringBuilder sql, ReplayEvent e)
    {
        var a = e.Arrival;
        switch (e.Kind)
        {
            case "register":
                Register(sql, a);
                Outbox(sql, e, "ArrivalRegistered", "arrival",
                    $"'arrivalId', {G(a.Id)}, 'patientId', {G(a.Patient.Id)}, 'token', {TokenOf(a)}, 'possibleMlc', false, 'registeredBy', {G(Ids.Deo(a.SiteNo))}, 'registeredRole', 'DEO', 'broughtDead', {B(a.BroughtDead)}, 'isUnknown', {B(a.Patient.IsUnknown)}");
                break;
            case "triage":
                Triage(sql, a, a.Triage!);
                Outbox(sql, e, "TriageRecorded", "arrival", $"'arrivalId', {G(a.Id)}, 'triageId', {G(a.Triage!.Id)}, 'seq', 1, 'zone', {L(a.Triage.Confirmed)}");
                break;
            case "retriage":
                Triage(sql, a, a.Triage!);
                Outbox(sql, e, "TriageRecorded", "arrival", $"'arrivalId', {G(a.Id)}, 'triageId', {G(a.Triage!.Id)}, 'seq', {a.Triage.Seq}, 'zone', {L(a.Triage.Confirmed)}");
                break;
            case "seen":
            case "handover":
                // A handover is the incoming doctor's contact, which the API also raises as ArrivalSeen.
                Outbox(sql, e, "ArrivalSeen", "arrival", $"'arrivalId', {G(a.Id)}, 'status', {L(a.Status)}");
                break;
            default:
                Disposition(sql, a, a.Disposition!);
                Outbox(sql, e, "DispositionRecorded", "arrival", $"'arrivalId', {G(a.Id)}, 'kind', {L(a.Disposition!.Kind)}, 'zone', {L(a.Zone)}");
                break;
        }

        State(sql, a, e.At);
        var display = Changes.ForDisplay("", a.Status, a.Zone);
        Outbox(sql, e, Changes.DisplayType, "display", $"'token', {TokenOf(a)}, 'zone', {L(display.Zone)}, 'state', {L(display.State)}");
    }

    /// <summary>The seeded device of a site and kind (<c>deploy/db/seed/dev-seed.sql</c>: k = 1 tablet, 2 desk, 3 workstation, 4 display).</summary>
    public static Guid SeededDevice(int site, int k) => Guid.Parse($"01930000-0003-7000-8000-{site * 10 + k:000000000000}");

    /// <summary>The device planted with a stuck backlog for the ops view's N33 alert (listed in the manifest).</summary>
    public static Guid StuckDevice => SeededDevice(3, 1);

    /// <summary>
    /// The demo's devices for the ops view (S7): every seeded device seen in the last minute with an empty queue and protected
    /// storage, except the planted one: site 3's tablet, last seen 14 minutes ago holding 2 commands for 16 minutes (N33 alert).
    /// </summary>
    public static string DeviceState(DateTimeOffset now)
    {
        var sql = new StringBuilder(Begin);
        for (var site = 1; site <= 7; site++)
        {
            for (var k = 1; k <= 4; k++)
            {
                var id = SeededDevice(site, k);
                var stuck = id == StuckDevice;
                var seen = stuck ? now.AddMinutes(-14) : now.AddSeconds(-((site * 13 + k * 7) % 50));
                sql.Append($"""
                    update identity.device set last_seen_at = {T(seen)}, sync_backlog = {(stuck ? 2 : 0)}, sync_oldest_at = {(stuck ? T(now.AddMinutes(-16)) : "null")},
                      sync_reported_at = {T(seen)}, storage_persisted = {B(k != 4)} where id = {G(id)};

                    """);
            }
        }

        return sql.Append(Commit).ToString();
    }

    /// <summary>
    /// The visits that arrived before $1 and are still open, found by index as the board finds them, each under the lock that the app
    /// takes for a patient (<c>TriageEndpoints.LockAsync</c>). One that a visitor is changing now is left for the next run. Practice
    /// patients stay as they are.
    /// </summary>
    public const string LockOldVisits = """
        with old as materialized (
            select a.id from (select arrival_id from triage.arrival_state where status <> 'closed'
                              union
                              select arrival_id from triage.arrival_without_state) o
              join registration.arrival a on a.id = o.arrival_id
             where a.arrived_at < $1 and not a.is_training)
        select id from old where pg_try_advisory_xact_lock(hashtextextended(id::text, 0))
        """;

    /// <summary>
    /// Closes the visits in $2 at $1, already locked by <see cref="LockOldVisits"/>, and returns how many. A decision that is already
    /// there is kept. The invented ones carry the flag <c>demo_auto_closed</c>.
    /// </summary>
    public const string CloseOldVisits = """
        with old as materialized (
            select a.id, a.site_id, a.token, s.first_doctor_at, d.kind as decided,
                   coalesce(d.kind, case when a.brought_dead_flag and s.latest_triage_id is null and s.first_doctor_at is null then 'brought_dead'
                                         when s.first_doctor_at is null then 'absconded'
                                         when s.current_zone = 'red' then 'admitted_ward'
                                         else 'discharged' end) as kind,
                   least($1, greatest(a.arrived_at, s.first_doctor_at, d.at,
                       (select max(t.performed_at) from triage.triage t where t.site_id = a.site_id and t.arrival_id = a.id)) + interval '30 minutes') as at,
                   coalesce(s.responsible_doctor_id,
                       (select r.staff_id from identity.staff_role r where r.site_id = a.site_id and r.role = 'Doctor' order by r.staff_id limit 1)) as doctor_id
              from registration.arrival a
              left join triage.arrival_state s on s.arrival_id = a.id
              left join triage.disposition d on d.arrival_id = a.id
             where a.id = any($2) and s.status is distinct from 'closed'),
        decision as (
            insert into triage.disposition (arrival_id, site_id, kind, at, received_at, doctor_id, first_doctor_at, validation_flags)
            select id, site_id, kind, at, at, doctor_id, case when kind = 'brought_dead' then coalesce(first_doctor_at, at) else first_doctor_at end, '{demo_auto_closed}'
              from old where decided is null
            on conflict (arrival_id) do nothing),
        exit as (
            insert into triage.ed_exit (arrival_id, site_id, at, received_at, recorded_by, recorded_by_role, validation_flags)
            select id, site_id, at, at, doctor_id, 'Doctor', '{demo_auto_closed}' from old
            on conflict (arrival_id) do nothing),
        state as (
            insert into triage.arrival_state (arrival_id, site_id, current_zone, current_zone_at, stage, status, mlc_status, is_pregnant, has_drug_allergy, first_doctor_at)
            select id, site_id, case when kind = 'brought_dead' then 'black' end, case when kind = 'brought_dead' then at end,
                   'closed', 'closed', 'none', false, false, case when kind = 'brought_dead' then at end
              from old
            on conflict (arrival_id) do update set stage = 'closed', status = 'closed', next_retriage_due_at = null,
                current_zone = coalesce(excluded.current_zone, arrival_state.current_zone),
                current_zone_at = coalesce(excluded.current_zone_at, arrival_state.current_zone_at),
                first_doctor_at = coalesce(arrival_state.first_doctor_at, excluded.first_doctor_at)
            returning arrival_id, current_zone),
        conflicts as (
            update platform.sync_conflict c set status = 'resolved', outcome = 'visit_ended', resolved_by = o.doctor_id, resolved_at = $1
              from old o where c.arrival_id = o.id and c.kind = 'zone_conflict' and c.status = 'open'),
        events as (
            insert into platform.outbox (id, site_id, type, entity, entity_id, payload, occurred_at)
            select gen_random_uuid(), o.site_id, e.type, e.entity, o.id::text, e.payload, now()
              from old o join state s on s.arrival_id = o.id
             cross join lateral (values
                ('DispositionRecorded', 'arrival', jsonb_build_object('arrivalId', o.id, 'kind', o.kind, 'zone', s.current_zone)),
                ('DisplayTokenChanged', 'display', jsonb_build_object('token', o.token, 'zone', null, 'state', 'removed'))) e(type, entity, payload))
        select count(*) from old
        """;

    private static void Register(StringBuilder sql, SyntheticArrival a)
    {
        var p = a.Patient;
        // Patients are written only with their first arrival: the patient policy hides a patient until an arrival links it, and
        // ON CONFLICT would need to see it.
        if (a.NewPatient)
        {
            sql.Append($"""
                insert into registration.patient (id, uhid, uhid_source, name, sex, birth_date, age_estimate_years, phone, address, is_unknown, identifying_marks, created_at, created_by)
                select {G(p.Id)}, {L(p.Uhid)}, {L(p.Uhid is null ? null : "ehealth_search")}, {L(p.Name)}, {L(p.Sex)}, {L(p.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))}::date, {N(p.AgeEstimateYears)}, {L(p.Phone)}, {L(p.Address)}, {B(p.IsUnknown)}, {L(p.IdentifyingMarks)}, {T(p.CreatedAt)}::timestamptz, {G(Ids.Deo(a.SiteNo))}::uuid
                 where not exists (select 1 from registration.arrival where id = {G(a.Id)});

                """);
        }

        sql.Append($"""
            with token as (
                insert into registration.token_counter (site_id, day, last_no)
                select {G(a.SiteId)}, {L(Day(a))}, 1 where not exists (select 1 from registration.arrival where id = {G(a.Id)})
                on conflict (site_id, day) do update set last_no = registration.token_counter.last_no + 1
                returning last_no)
            insert into registration.arrival (id, site_id, patient_id, token, token_day, arrived_at, received_at, mode_of_arrival, brought_dead_flag, phone_skip_reason, address_skip_reason, guardian_name, guardian_relation, validation_flags, version, is_synthetic, is_training, created_at, created_by)
            select {G(a.Id)}, {G(a.SiteId)}, {G(p.Id)}, last_no::text, {L(Day(a))}, {T(a.ArrivedAt)}, {T(a.ArrivedAt)}, {L(a.Mode)}, {B(a.BroughtDead)}, {L(a.PhoneSkipReason)}, {L(a.AddressSkipReason)}, {L(a.GuardianName)}, {L(a.GuardianRelation)}, {Flags(a.Flags)}, 1, true, false, {T(a.ArrivedAt)}, {G(Ids.Deo(a.SiteNo))}
              from token;

            """);
    }

    private static void Triage(StringBuilder sql, SyntheticArrival a, SyntheticTriage t) => sql.Append($"""
        insert into triage.triage (id, arrival_id, site_id, seq, performed_at, clinical_at, received_at, triaged_by, triaged_by_role, rule_version_id, inputs, validation_flags, suggested_zone, fired_rules, confirmed_zone, override_reason, override_reason_code, override_note, server_zone, server_rule_version_id, server_result, mismatch_flag, offline, remark, retriage_due_at)
        values ({G(t.Id)}, {G(a.Id)}, {G(a.SiteId)}, {t.Seq}, {T(t.PerformedAt)}, {T(t.ClinicalAt)}, {T(t.ReceivedAt)}, {G(t.TriagedBy)}, 'Nurse', '{VitalsPool.RuleVersionId}', {L(t.Inputs)}::jsonb, {Flags(t.Flags)}, {L(t.Suggested)}, {L(JsonSerializer.Serialize(t.FiredRules))}::jsonb, {L(t.Confirmed)}, {L(t.OverrideReason)}, {L(t.OverrideReasonCode)}, {L(t.OverrideNote)}, {L(t.Suggested)}, '{VitalsPool.RuleVersionId}', {L(t.Result)}::jsonb, false, {B(t.Offline)}, {L(t.Remark)}, {T(t.NextDueAt)})
        on conflict (id) do nothing;

        """);

    private static void Disposition(StringBuilder sql, SyntheticArrival a, SyntheticDisposition d) => sql.Append($"""
        insert into triage.disposition (arrival_id, site_id, kind, at, received_at, doctor_id, first_doctor_at, validation_flags)
        values ({G(a.Id)}, {G(a.SiteId)}, {L(d.Kind)}, {T(d.At)}, {T(d.At)}, {G(d.DoctorId)}, {T(a.FirstDoctorAt)}, {Flags([])})
        on conflict (arrival_id) do nothing;
        -- A synthetic stay ends when the patient leaves (ADR 0025): Left ED at the decision's time, so the arrival is closed.
        insert into triage.ed_exit (arrival_id, site_id, at, received_at, recorded_by, recorded_by_role, validation_flags)
        values ({G(a.Id)}, {G(a.SiteId)}, {T(d.At)}, {T(d.At)}, {G(d.DoctorId)}, 'Doctor', {Flags([])})
        on conflict (arrival_id) do nothing;

        """);

    /// <summary>Triage-owned derived state (ADR 0015 B8); like the API, an arrival has none until it is triaged or disposed.</summary>
    private static void State(StringBuilder sql, SyntheticArrival a, DateTimeOffset at)
    {
        if (a.Triage is null && a.Disposition is null)
        {
            return;
        }

        // An arrival triaged only on paper and never keyed in has no zone; its disposition closes it.
        DateTimeOffset? zoneAt = a.Zone == "black" ? a.Disposition!.At : a.Triage?.PerformedAt;
        var doctor = a.ResponsibleDoctorAt(at);
        var pregnant = a.Triage?.Inputs.Contains("\"pregnancy\":\"pregnant\"", StringComparison.Ordinal) ?? false;
        sql.Append($"""
            insert into triage.arrival_state (arrival_id, site_id, current_zone, current_zone_at, next_retriage_due_at, stage, status, mlc_status, is_pregnant, has_drug_allergy, first_doctor_at, responsible_doctor_id, latest_triage_id)
            values ({G(a.Id)}, {G(a.SiteId)}, {L(a.Zone)}, {T(zoneAt)}, {T(a.NextRetriageDueAt)}, {L(a.Stage)}, {L(a.Status)}, 'none', {B(pregnant)}, false, {T(a.FirstDoctorAt)}, {G(doctor)}, {G(a.Triage?.Id)})
            on conflict (arrival_id) do update set current_zone = excluded.current_zone, current_zone_at = excluded.current_zone_at,
                next_retriage_due_at = excluded.next_retriage_due_at, stage = excluded.stage, status = excluded.status,
                first_doctor_at = excluded.first_doctor_at, responsible_doctor_id = excluded.responsible_doctor_id, latest_triage_id = excluded.latest_triage_id;

            """);
    }

    /// <summary>An outbox row with an id derived from the arrival and event, so re-running a file adds no second event.</summary>
    private static void Outbox(StringBuilder sql, ReplayEvent e, string type, string entity, string fields)
    {
        // Re-triages add their seq and handovers their time: one arrival has several of each.
        var kind = e.Kind switch
        {
            "retriage" => $"retriage{e.Arrival.Triage!.Seq}",
            "handover" => $"handover{e.At.ToUnixTimeSeconds()}",
            _ => e.Kind,
        };
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{e.Arrival.Id}:{kind}:{type}"));
        hash[6] = (byte)(0x70 | (hash[6] & 0x0F));
        hash[8] = (byte)(0x80 | (hash[8] & 0x3F));
        sql.Append($"""
            insert into platform.outbox (id, site_id, type, entity, entity_id, payload, occurred_at)
            values ({G(new Guid(hash.AsSpan(0, 16), bigEndian: true))}, {G(e.Arrival.SiteId)}, {L(type)}, {L(entity)}, {L(e.Arrival.Id.ToString())}, jsonb_build_object({fields}), now())
            on conflict (id) do nothing;

            """);
    }

    private static string TokenOf(SyntheticArrival a) => $"(select token from registration.arrival where id = {G(a.Id)})";

    private static string Day(SyntheticArrival a) => a.TokenDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string L(string? s) => s is null ? "null" : "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string G(Guid? g) => g is null ? "null" : $"'{g}'";

    private static string T(DateTimeOffset? t) => t is null ? "null" : $"'{t.Value.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)}'";

    private static string N(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "null";

    private static string B(bool b) => b ? "true" : "false";

    private static string Flags(string[] flags) => flags.Length == 0 ? "'{}'::text[]" : $"array[{string.Join(", ", flags.Select(f => L(f)))}]::text[]";
}
