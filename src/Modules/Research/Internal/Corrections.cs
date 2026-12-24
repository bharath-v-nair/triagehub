using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Research.Internal;

/// <summary>
/// Applies closed answers to the reporting copy (ADR 0033): after every rebuild, and at once when a query is closed. Running it
/// twice changes nothing. The clinical record keeps its value; the query and the audit log hold both.
/// </summary>
internal static class Corrections
{
    // For one field asked about twice, the last answer counts. "not available" for an impossible value removes the value: it is
    // known to be wrong, and the gap it leaves is not asked about again. A corrected time for a late entry is the triage time.
    private const string Sql = """
        with given as (
          -- An answer about a triage holds only while that triage is still the first one: an offline tablet can send an earlier one later.
          select q.* from research.data_query q
           where q.status = 'closed' and (q.triage_id is null or q.triage_id = research.first_triage(q.research_id, 'infinity'))),
        last as (
          select distinct on (q.research_id, f.field) q.research_id, q.answer, q.new_value, f.field
            from given q
            cross join lateral (values (case q.field when 'received_at' then 'triaged_at' else q.field end)) f (field)
           where q.answer in ('corrected', 'duplicate')
              or q.answer = 'not_available' and (q.check_code like '%\_impossible' or q.check_code = 'triage_before_arrival')
           order by q.research_id, f.field, q.answered_at desc),
        fix as (
          select research_id,
                 max(new_value) filter (where field = 'temperature_c') as temperature_c,
                 max(new_value) filter (where field = 'respiratory_rate') as respiratory_rate,
                 max(new_value) filter (where field = 'spo2') as spo2,
                 max(new_value) filter (where field = 'heart_rate') as heart_rate,
                 max(new_value) filter (where field = 'systolic_bp') as systolic_bp,
                 max(new_value) filter (where field = 'triaged_at') as triaged_at,
                 max(new_value) filter (where field = 'arrived_at') as arrived_at,
                 array_agg(field) filter (where answer = 'not_available') as unknown,
                 bool_or(field = 'phone_reason') as phone_reason,
                 bool_or(field = 'override_reason') as override_reason,
                 bool_or(answer = 'duplicate') as duplicate
            from last group by research_id),
        done as (
          select research_id, coalesce(array_agg(distinct code) filter (where code <> ''), array[]::text[]) as checks
            from (select * from given where check_code <> 'paper_entries_differ') q
            cross join lateral (values
              -- A corrected time can still be before the arrival: the check itself decides again.
              (case when q.check_code <> 'triage_before_arrival' or q.answer <> 'corrected' then q.check_code else '' end),
              (case when q.answer = 'not_available' then replace(q.check_code, '_impossible', '_missing') else '' end)) c (code)
           group by research_id)
        update analytics.research_visit v
           set arrived_at = coalesce(f.arrived_at::timestamptz, v.arrived_at),
               temperature_c = case when 'temperature_c' = any (f.unknown) then null else coalesce(f.temperature_c::numeric, v.temperature_c) end,
               respiratory_rate = case when 'respiratory_rate' = any (f.unknown) then null else coalesce(f.respiratory_rate::numeric, v.respiratory_rate) end,
               spo2 = case when 'spo2' = any (f.unknown) then null else coalesce(f.spo2::numeric, v.spo2) end,
               heart_rate = case when 'heart_rate' = any (f.unknown) then null else coalesce(f.heart_rate::numeric, v.heart_rate) end,
               systolic_bp = case when 'systolic_bp' = any (f.unknown) then null else coalesce(f.systolic_bp::numeric, v.systolic_bp) end,
               triaged_at = case when 'triaged_at' = any (f.unknown) then null else coalesce(f.triaged_at::timestamptz, v.triaged_at) end,
               -- Counted from the time that was wrong: unknown now.
               retriage_due = case when 'triaged_at' = any (f.unknown) or f.triaged_at is not null then null else v.retriage_due end,
               retriage_on_time = case when 'triaged_at' = any (f.unknown) or f.triaged_at is not null then null else v.retriage_on_time end,
               phone_reason_missing = v.phone_reason_missing and not coalesce(f.phone_reason, false),
               override_reason_missing = v.override_reason_missing and not coalesce(f.override_reason, false),
               duplicate_confirmed = coalesce(f.duplicate, false),
               resolved_checks = d.checks
          from done d left join fix f using (research_id)
         where v.research_id = d.research_id
        """;

    public static async Task ApplyAsync(RequestTransaction system, CancellationToken cancel)
    {
        await using var command = system.CreateCommand(Sql);
        await command.ExecuteNonQueryAsync(cancel);
    }
}
