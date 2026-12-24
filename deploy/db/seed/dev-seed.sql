-- Minimal deterministic development seed: 7 sites, staff with roles, devices. Synthetic only: sites are
-- placeholders and staff are named by role and site, never like real people. Fixed UUIDv7-shaped ids
-- (time prefix 0193...) so tests and fixtures can refer to them. Runs as triagehub_system; safe to re-run.
begin;
select set_config('app.scope', 'system', true);

-- id blocks: 0000 sites, 0001 staff, 0002 staff roles, 0003 devices, 0010 rule versions (v1 and v2 come from the Rules migrations)
insert into trial.site (id, code, name, district, is_lead, timezone)
select ('01930000-0000-7000-8000-' || lpad(n::text, 12, '0'))::uuid,
       'S' || lpad(n::text, 2, '0'),
       'Trial site S' || lpad(n::text, 2, '0') || case when n = 1 then ' (lead)' else '' end,
       null, n = 1, 'Asia/Kolkata'
  from generate_series(1, 7) as n
on conflict (id) do nothing;

-- Four site roles per site (staff n = site * 10 + k) and six central roles (n = 1 to 6).
with seed_staff as (
    select s.n * 10 + r.k as n, ('01930000-0000-7000-8000-' || lpad(s.n::text, 12, '0'))::uuid as site_id,
           'S' || lpad(s.n::text, 2, '0') as code, r.role, r.title
      from generate_series(1, 7) as s (n)
     cross join (values (1, 'DEO', 'DEO'), (2, 'Nurse', 'Nurse'), (3, 'Doctor', 'Doctor'), (4, 'HospitalManager', 'Manager')) as r (k, role, title)
    union all
    select k, null, 'central', role, title
      from (values (1, 'Coordinator', 'Coordinator'), (2, 'Admin', 'Admin'), (3, 'Analyst', 'Analyst'), (4, 'Biostatistician', 'Biostatistician'), (5, 'PI', 'PI'), (6, 'ClinicalArchitect', 'Architect')) as c (k, role, title)
), staff as (
    insert into identity.staff (id, user_name, display_name, is_active)
    select ('01930000-0001-7000-8000-' || lpad(n::text, 12, '0'))::uuid, lower(code || '.' || title), title || ' ' || code, true
      from seed_staff
    on conflict (id) do nothing
)
insert into identity.staff_role (id, staff_id, role, site_id, valid_from)
select ('01930000-0002-7000-8000-' || lpad(n::text, 12, '0'))::uuid,
       ('01930000-0001-7000-8000-' || lpad(n::text, 12, '0'))::uuid,
       role, site_id, timestamptz '2026-01-01 00:00+05:30'
  from seed_staff
on conflict (id) do nothing;

insert into identity.device (id, site_id, kind, label, enrolled_at)
select ('01930000-0003-7000-8000-' || lpad((s.n * 10 + d.k)::text, 12, '0'))::uuid,
       ('01930000-0000-7000-8000-' || lpad(s.n::text, 12, '0'))::uuid,
       d.kind, 'S' || lpad(s.n::text, 2, '0') || ' ' || d.kind, timestamptz '2026-01-01 00:00+05:30'
  from generate_series(1, 7) as s (n)
 cross join (values (1, 'tablet'), (2, 'desk'), (3, 'workstation'), (4, 'display')) as d (k, kind)
on conflict (id) do nothing;

-- Rule version 1 in effect at every site from 1 Jan 2026 (ADR 0007: rollout per site with an effective-from time).
insert into rules.site_rule_rollout (site_id, rule_version_id, effective_from)
select ('01930000-0000-7000-8000-' || lpad(n::text, 12, '0'))::uuid, '01930000-0010-7000-8000-000000000001', '2026-01-01T00:00:00+05:30'
  from generate_series(1, 7) as n
on conflict do nothing;

-- Rule version 2 (step R1: "No pulse", cervical-spine answer) in effect at every site from 9 Nov 2026; v1 stays for older triages.
insert into rules.site_rule_rollout (site_id, rule_version_id, effective_from)
select ('01930000-0000-7000-8000-' || lpad(n::text, 12, '0'))::uuid, '01930000-0010-7000-8000-000000000002', '2026-11-09T00:00:00+05:30'
  from generate_series(1, 7) as n
on conflict do nothing;

-- Trial control (ADR 0034): the actual switch at S01 to S05 (S02 two days late), and one move
-- that waits for a second person: the PI asked for it, so the coordinator can decide it. The planned periods come from
-- the generated history: site n switches 30 * n days after 1 Jul 2026. The list is fixed, not "every day that has passed":
-- this file runs again at each start, and a switch that no person recorded must stay "due".
insert into trial.schedule_change (id, site_id, kind, from_date, to_date, reason_code, requested_by, requested_by_name, requested_at,
                                   status, decided_by, decided_by_name, decided_at)
select ('01930000-0020-7000-8000-' || lpad(n::text, 12, '0'))::uuid, ('01930000-0000-7000-8000-' || lpad(n::text, 12, '0'))::uuid,
       'actual', null, d.day, case n when 2 then 'training_incomplete' else 'as_planned' end,
       '01930000-0001-7000-8000-000000000001', 'Coordinator central', d.day + time '18:00' at time zone 'Asia/Kolkata',
       'approved', '01930000-0001-7000-8000-000000000005', 'PI central', d.day + time '19:00' at time zone 'Asia/Kolkata'
  from generate_series(1, 5) as n
 cross join lateral (select date '2026-07-01' + 30 * n + case n when 2 then 2 else 0 end as day) as d
on conflict do nothing;

insert into trial.schedule_change (id, site_id, kind, from_date, to_date, reason_code, requested_by, requested_by_name, requested_at, status)
select '01930000-0021-7000-8000-000000000007', '01930000-0000-7000-8000-000000000007', 'plan', date '2027-01-27', date '2027-02-03',
       'training_incomplete', '01930000-0001-7000-8000-000000000005', 'PI central', timestamptz '2026-12-22 11:00+05:30', 'pending'
on conflict do nothing;

commit;
