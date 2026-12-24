using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Research.Internal;

/// <summary>One finished refresh of the reporting copy.</summary>
internal sealed record RefreshRun(string Reason, DateTimeOffset FinishedAt, int Rows);

/// <summary>
/// Rebuilds <c>analytics.research_visit</c> from the clinical tables (ADR 0033) in one transaction as the system role: readers
/// see the old copy until the new one commits, and a failed refresh leaves the old copy in place. Pseudonyms are kept, so a
/// record has the same research id in every refresh. It reads clinical tables and never writes one.
/// </summary>
internal sealed class ReportingCopy(IServiceScopeFactory scopes, TimeProvider time, IHostApplicationLifetime lifetime)
{
    private readonly Lock _gate = new();
    private Task<RefreshRun>? _manual;

    /// <summary>A refresh asked for by a person is still running.</summary>
    public bool Refreshing => _manual is { IsCompleted: false };

    /// <summary>
    /// Starts a refresh that outlives the request, or joins the one already running: a request holds an idle transaction that
    /// PostgreSQL ends after 30 s, so a long refresh must not depend on it.
    /// </summary>
    public Task<RefreshRun> StartAsync(RequestActor requestedBy)
    {
        lock (_gate)
        {
            return Refreshing ? _manual! : _manual = Task.Run(() => RefreshAsync("manual", requestedBy, lifetime.ApplicationStopping));
        }
    }

    // Two refreshes at once would insert the same rows twice: the second waits here, then rebuilds.
    private const string OneAtATime = "select pg_advisory_xact_lock(hashtext('research.refresh'))";

    /// <summary>True when no refresh is running, and then none starts before this transaction ends.</summary>
    public const string TryAlone = "select pg_try_advisory_xact_lock(hashtext('research.refresh'))";

    private const string Pseudonyms = """
        insert into research.pseudonym (source_id, kind)
        select a.id, 'visit' from registration.arrival a where not a.is_training
        union
        select a.patient_id, 'person' from registration.arrival a where not a.is_training
        union
        select f.id, 'visit' from paper.form f
        union
        select md5(f.id::text || 'person')::uuid, 'person' from paper.form f
        on conflict (source_id) do nothing
        """;

    private const string AgeBand = "case when g.age is null then null when g.age >= 90 then '90+' else (g.age / 5 * 5) || '-' || (g.age / 5 * 5 + 4) end";

    private const string PlannedPeriod = """
        left join lateral (select m.period_index, m.planned_mode from trial.site_mode_period m
                            where m.site_id = a.site_id and a.day between m.planned_starts_on and m.planned_ends_on
                            order by m.period_index desc limit 1) p on true
        """;

    // A lowering, with "incomplete" as Yellow (ADR 0023; also written in LoweringCounts).
    private const string Lowered = "((t.suggested_zone = 'red' and t.confirmed_zone <> 'red') or (t.suggested_zone in ('yellow', 'incomplete') and t.confirmed_zone = 'green'))";

    // The first triage by clinical time, not by receipt (seq): an offline tablet's first triage can arrive after a re-triage. A
    // reason is due only for a lowering. A vital that is not a number is null. Age is in
    // whole years on the day, then a 5-year band. No name, phone, address, UHID, birth date, staff id, token or free text.
    // A re-triage is due when its due time came while the patient was in the department (up to the refresh, $1), and on time when the next
    // triage was made by then. One triage without a stored due time leaves both counts of the visit empty: unknown, not zero.
    private const string Rows = $"""
        insert into analytics.research_visit
               (research_id, person_id, site_id, day, week_start, arrived_at,
                period_index, site_mode, mode_of_arrival, sex,
                age_band,
                brought_dead, unknown_patient, phone_reason_missing,
                triaged_at, received_at,
                respiratory_rate, spo2, heart_rate,
                systolic_bp, temperature_c,
                temperature_not_measured,
                suggested_zone, zone,
                override_reason_missing,
                triage_count, first_doctor_at, disposition, disposition_at, retriage_due, retriage_on_time)
        select v.research_id, person.research_id, a.site_id, a.token_day, date_trunc('week', a.token_day)::date, a.arrived_at,
               p.period_index, p.planned_mode, a.mode_of_arrival, pt.sex,
               {AgeBand},
               coalesce(a.brought_dead_flag, false), pt.is_unknown, pt.phone is null and a.phone_skip_reason is null,
               t.clinical_at, t.received_at,
               research.vital(t.inputs, 'respiratoryRate'), research.vital(t.inputs, 'spo2'), research.vital(t.inputs, 'heartRate'),
               research.vital(t.inputs, 'systolicBp'), research.vital(t.inputs, 'temperatureC'),
               coalesce(t.inputs -> 'temperatureNotMeasured' = 'true'::jsonb, false),
               t.suggested_zone, t.confirmed_zone,
               coalesce({Lowered}
                        and nullif(trim(t.override_reason), '') is null and nullif(trim(t.override_note), '') is null
                        and coalesce(t.override_reason_code, 'other') in ('other', 'clinical_judgement'), false),
               n.triages, s.first_doctor_at, d.kind, d.at, n.due, n.on_time
          from (select r.*, r.token_day as day from registration.arrival r) a
          join registration.patient pt on pt.id = a.patient_id
          join research.pseudonym v on v.source_id = a.id
          join research.pseudonym person on person.source_id = a.patient_id
          {PlannedPeriod}
          left join lateral (select f.* from triage.triage f where f.site_id = a.site_id and f.arrival_id = a.id
                              order by f.clinical_at, f.seq limit 1) t on true
          left join triage.arrival_state s on s.arrival_id = a.id
          left join triage.disposition d on d.arrival_id = a.id
          left join triage.ed_exit e on e.arrival_id = a.id
          cross join lateral (
            select count(*)::int as triages,
                   case when bool_or(x.due is null) then null else count(*) filter (where x.due < x.until)::int end as due,
                   case when bool_or(x.due is null) then null else count(*) filter (where x.due < x.until and x.next_at <= x.due)::int end as on_time
              from (select r.retriage_due_at as due, lead(r.clinical_at) over (order by r.clinical_at, r.seq) as next_at,
                           least(e.at, case when d.kind in ('died_in_ed', 'brought_dead') then d.at end, $1) as until
                      from triage.triage r where r.site_id = a.site_id and r.arrival_id = a.id) x) n
          cross join lateral (select coalesce(extract(year from age(a.token_day, pt.birth_date))::int, pt.age_estimate_years) as age) g
         where not a.is_training
        """;

    // The paper forms of the control period (ADR 0045), the settled entry of a form or else the first. $1 to $3 are the sites and the
    // first and last day of their paper periods: a form outside them does not count. A blank field stays empty, and what a form cannot
    // say (re-triages, the reason for a lowering, a phone number) is unknown or not asked. Each form is a person of its own.
    private const string PaperRows = $"""
        insert into analytics.research_visit
               (research_id, person_id, site_id, day, week_start, arrived_at, period_index, site_mode, mode_of_arrival, sex, age_band,
                brought_dead, unknown_patient, phone_reason_missing, triaged_at, received_at,
                respiratory_rate, spo2, heart_rate, systolic_bp, temperature_c, temperature_not_measured,
                suggested_zone, zone, override_reason_missing, triage_count, first_doctor_at, disposition, disposition_at, source, entries_differ)
        select v.research_id, person.research_id, a.site_id, a.day, date_trunc('week', a.day)::date, (a.content ->> 'arrivedAt')::timestamptz,
               p.period_index, p.planned_mode, a.content ->> 'modeOfArrival', a.content ->> 'sex', {AgeBand},
               coalesce(a.content ->> 'disposition' = 'brought_dead', false), coalesce((a.content ->> 'nameBlank')::boolean, false), false,
               (a.content ->> 'examinedAt')::timestamptz, case when t.triaged then a.entered_at end,
               research.vital(a.content, 'respiratoryRate'), research.vital(a.content, 'spo2'), research.vital(a.content, 'heartRate'),
               research.vital(a.content, 'systolicBp'), research.vital(a.content, 'temperatureC'), false,
               t.suggested_zone, t.confirmed_zone, coalesce({Lowered}, false), case when t.triaged then 1 else 0 end,
               (a.content ->> 'firstDoctorAt')::timestamptz, a.content ->> 'disposition', (a.content ->> 'dispositionAt')::timestamptz,
               'paper', a.status = 'differs'
          from paper.current_form a
          join unnest($1::uuid[], $2::date[], $3::date[]) as w (site_id, first_day, last_day)
            on w.site_id = a.site_id and a.day between w.first_day and w.last_day
          join research.pseudonym v on v.source_id = a.id
          join research.pseudonym person on person.source_id = md5(a.id::text || 'person')::uuid
          {PlannedPeriod}
          cross join lateral (select floor(research.vital(a.content, 'ageMonths') / 12)::int as age) g
          -- The same list as PaperValues.Triaged.
          cross join lateral (select a.content ?| array['zone', 'examinedAt', 'ticked', 'avpu', 'respiratoryRate', 'spo2', 'heartRate', 'systolicBp',
                                                        'diastolicBp', 'gcs', 'singleBreathCount', 'temperatureC', 'grbsMgDl'] as triaged) f
          cross join lateral (select f.triaged, case when f.triaged then a.rule_zone end as suggested_zone, a.content ->> 'zone' as confirmed_zone) t
        """;

    public async Task<RefreshRun> RefreshAsync(string reason, RequestActor? requestedBy, CancellationToken cancel)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var transaction = services.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancel);
        if (requestedBy?.StaffId is { } staffId)
        {
            services.GetRequiredService<RequestActor>().Set(staffId, requestedBy.Role ?? "", requestedBy.DeviceId);
        }

        var started = time.GetUtcNow();
        await ExecuteAsync(transaction, OneAtATime, cancel);
        await ExecuteAsync(transaction, Pseudonyms, cancel);
        await ExecuteAsync(transaction, "delete from analytics.research_visit", cancel);
        var rows = await ExecuteAsync(transaction, Rows, cancel, started);
        var periods = await services.GetRequiredService<IPaperPeriods>().AllAsync(cancel);
        rows += await ExecuteAsync(transaction, PaperRows, cancel,
            periods.Keys.ToArray(), periods.Values.Select(p => p.From).ToArray(), periods.Values.Select(p => p.To).ToArray());
        await Corrections.ApplyAsync(transaction, cancel);
        // Every row is new. Until the planner knows them, the counts of a whole trial (130,000 visits) run for more than 25 s, not under 2.
        await ExecuteAsync(transaction, "analyze analytics.research_visit", cancel);
        var finished = time.GetUtcNow();
        await using (var log = transaction.CreateCommand(
            "insert into research.refresh_run (id, reason, requested_by, started_at, finished_at, row_count) values ($1, $2, $3, $4, $5, $6)",
            services.GetRequiredService<IIdGenerator>().NewId(), reason,
            new NpgsqlParameter { Value = (object?)requestedBy?.StaffId ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid }, started, finished, rows))
        {
            await log.ExecuteNonQueryAsync(cancel);
        }

        await services.GetRequiredService<AuditWriter>().WriteAsync(
            [new AuditEntry("research.refresh", "analytics.research_visit", null, null, null, new JsonObject { ["reason"] = reason, ["rows"] = rows })], cancel);
        await transaction.CommitAsync(cancel);
        return new(reason, finished, rows);
    }

    /// <summary>The last finished refresh, or null before the first one.</summary>
    public async Task<RefreshRun?> LastAsync(CancellationToken cancel)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancel);
        await using var command = transaction.CreateCommand("select reason, finished_at, row_count from research.refresh_run order by finished_at desc limit 1");
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel) ? new(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetInt32(2)) : null;
    }

    private static async Task<int> ExecuteAsync(RequestTransaction transaction, string sql, CancellationToken cancel, params object[] values)
    {
        await using var command = transaction.CreateCommand(sql, values);
        command.CommandTimeout = 300;
        return await command.ExecuteNonQueryAsync(cancel);
    }
}
