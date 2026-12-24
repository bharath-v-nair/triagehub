using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// Finds the cases a person should look at (ADR 0041), as the system role. A case is one row for each sign and source row, so
/// looking again adds only what is new. The facts are codes and minutes: no name, no free text, no member of staff.
/// </summary>
internal sealed class SafetyFinder(IServiceScopeFactory scopes, TimeProvider time)
{
    /// <summary>How far back each look goes, by the arrival. The trend shows the same weeks.</summary>
    public const int Weeks = 12;

    private const string TryAlone = "select pg_try_advisory_xact_lock(hashtext('reporting.safety'))";

    // Zones by urgency: 1 red, 2 yellow (incomplete counts as yellow, ADR 0023), 3 green. A stub's triage that was copied to the
    // registered arrival, a training visit and a patient brought dead are left out, as in the lowering counts.
    // A wait is judged a day after the arrival, so that a "seen" entry from an offline tablet has come in; one case for each arrival.
    private const string Find = """
        with visit as (
          select a.id, a.site_id, a.arrived_at, a.token, a.token_day, d.kind as outcome, d.at as decided_at, s.first_doctor_at,
                 coalesce(e.at, d.at) as ended_at,
                 coalesce(e.kind = 'lwbs', false) or coalesce(d.kind = 'absconded' and s.first_doctor_at is null, false) as unseen
            from registration.arrival a
            left join triage.disposition d on d.arrival_id = a.id
            left join triage.ed_exit e on e.arrival_id = a.id
            left join triage.arrival_state s on s.arrival_id = a.id
           where a.arrived_at >= $1 and not a.is_training and d.kind is distinct from 'brought_dead'),
        triaged as (
          select v.*, t.id as triage_id, t.clinical_at, t.triaged_by_role, t.confirmed_zone, t.suggested_zone, t.server_zone, t.validation_flags,
                 t.override_reason_code,
                 case when 'override_reason_missing' = any(t.validation_flags) or (t.override_reason_code is null and t.override_reason is null) then 'reason'
                      when 'override_note_missing' = any(t.validation_flags) then 'note'
                      when t.override_reason_code is null then 'code' end as missing, z.given, z.device, least(z.device, z.server) as rules,
                 row_number() over (partition by t.arrival_id order by t.clinical_at, t.seq) as nth,
                 min(t.clinical_at) filter (where t.confirmed_zone = 'red') over (partition by t.arrival_id) as red_at
            from visit v
            join triage.triage t on t.site_id = v.site_id and t.arrival_id = v.id
           cross join lateral (select array_position(array['red', 'yellow', 'green'], t.confirmed_zone) as given,
                   array_position(array['red', 'yellow', 'green'], case t.suggested_zone when 'incomplete' then 'yellow' else t.suggested_zone end) as device,
                   array_position(array['red', 'yellow', 'green'], case t.server_zone when 'incomplete' then 'yellow' else t.server_zone end) as server) z),
        waited as (
          select f.*, least(f.given, f.rules) as measured, case least(f.given, f.rules) when 1 then $3::int else $4::int end as target,
                 floor(extract(epoch from coalesce(f.first_doctor_at, f.ended_at, $2) - f.arrived_at) / 60)::int as minutes
            from triaged f
           where f.nth = 1 and least(f.given, f.rules) < 3 and f.arrived_at <= $2 - interval '24 hours'
             and not exists (select 1 from reporting.safety_case c where c.source_id = f.id and c.sign in ('late_doctor', 'left_unseen'))),
        found as (
          select 'red_lowered' as kind, 'red_lowered' as sign, triage_id as source_id, id, site_id, clinical_at as at, token, token_day,
                 jsonb_build_object('given', confirmed_zone, 'rules', suggested_zone, 'role', triaged_by_role, 'reason', override_reason_code, 'missing', missing) as facts
            from triaged where suggested_zone = 'red' and given > 1
          union all
          select 'no_reason', 'no_reason', triage_id, id, site_id, clinical_at, token, token_day,
                 jsonb_build_object('given', confirmed_zone, 'rules', suggested_zone, 'role', triaged_by_role, 'reason', override_reason_code, 'missing', missing)
            from triaged where suggested_zone <> 'red' and given > device and missing in ('reason', 'note')
          union all
          select 'under_triage', 'rules_disagree', triage_id, id, site_id, clinical_at, token, token_day,
                 jsonb_build_object('given', confirmed_zone, 'rules', server_zone, 'device', suggested_zone, 'role', triaged_by_role)
            from triaged where rules < device and given > rules
          union all
          select 'under_triage', case when outcome = 'died_in_ed' then 'then_died' else 'green_then_icu' end, id, id, site_id, decided_at, token, token_day,
                 jsonb_build_object('given', confirmed_zone, 'rules', suggested_zone, 'role', triaged_by_role, 'outcome', outcome,
                                    'minutes', floor(extract(epoch from decided_at - arrived_at) / 60)::int)
            from triaged where nth = 1 and ((outcome = 'died_in_ed' and given > 1) or (outcome = 'admitted_icu' and given = 3))
          union all
          select 'under_triage', 'green_then_red', id, id, site_id, red_at, token, token_day,
                 jsonb_build_object('given', confirmed_zone, 'rules', suggested_zone, 'role', triaged_by_role,
                                    'minutes', floor(extract(epoch from red_at - clinical_at) / 60)::int)
            from triaged where nth = 1 and given = 3 and red_at is not null
          union all
          select 'long_delay', case when unseen then 'left_unseen' else 'late_doctor' end, id, id, site_id, arrived_at, token, token_day,
                 jsonb_build_object('given', confirmed_zone, 'rules', suggested_zone, 'minutes', minutes, 'target', target, 'seen', first_doctor_at is not null)
            from waited where unseen or minutes > 2 * target
          union all
          select 'incident', 'zone_conflict', c.id, v.id, v.site_id, c.created_at, v.token, v.token_day, jsonb_build_object('held', c.payload ->> 'heldZone')
            from platform.sync_conflict c join visit v on v.id = c.arrival_id where c.kind = 'zone_conflict')
        insert into reporting.safety_case (id, site_id, kind, sign, source_id, arrival_id, occurred_at, found_at, facts)
        select gen_random_uuid(), site_id, kind, sign, source_id, id, at, $2, facts || jsonb_build_object('token', token, 'day', token_day) from found
        on conflict (sign, source_id) do nothing
        """;

    /// <summary>Returns how many new cases there are; null when another run is at work.</summary>
    public async Task<int?> FindAsync(CancellationToken cancel)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancel);
        await using (var alone = transaction.CreateCommand(TryAlone))
        {
            if (await alone.ExecuteScalarAsync(cancel) is not true)
            {
                return null;
            }
        }

        var now = time.GetUtcNow();
        await using var command = transaction.CreateCommand(Find, now.AddDays(-7 * Weeks), now, Targets.Doctor("red"), Targets.Doctor("yellow"));
        command.CommandTimeout = 120;
        var found = await command.ExecuteNonQueryAsync(cancel);
        await transaction.CommitAsync(cancel);
        return found;
    }
}

/// <summary>Looks for new cases every hour (<c>Safety:Enabled=false</c> stops it). The board shows danger now; this is the review afterwards.</summary>
internal sealed class HourlySafetyLook(SafetyFinder finder, TimeProvider time, ILogger<HourlySafetyLook> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        try
        {
            do
            {
                try
                {
                    if (await finder.FindAsync(stoppingToken) is > 0 and var found)
                    {
                        logger.LogInformation("Safety review: {Found} new cases", found);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // The next look finds the same rows. Type only: a database message can quote a value.
                    logger.LogError("Looking for safety cases failed: {ExceptionType}", e.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}
