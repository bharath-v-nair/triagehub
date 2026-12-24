using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Ai.Internal.Migrations
{
    /// <summary>
    /// The data assistant's database side (ADR 0032): schema <c>analytics</c> with the pilot's dates and incidents, and
    /// three de-identified views over the live tables (<c>security_invoker</c>, so row-level security applies to whoever
    /// reads them). The read-only role <c>triagehub_analyst</c> may read the views, and on the base tables only the
    /// non-identifying columns the views read, of one site per transaction ('site' scope only).
    /// </summary>
    [DbContext(typeof(AiDbContext))]
    [Migration("20261215090000_DataAssistantViews")]
    internal sealed class DataAssistantViews : Migration
    {
        public const string AnalystRole = "triagehub_analyst";

        // Only a single site's scope: the analyst never reads all sites, and an unset scope matches no row.
        private const string SiteOnly = "current_setting('app.scope', true) = 'site' and site_id = nullif(current_setting('app.site_id', true), '')::uuid";

        private const string Ist = "'Asia/Kolkata'";

        // The base tables the views read, the columns the analyst may read, and its read policy. A patient has no site_id
        // (ADR 0015 B9): visible only through an arrival the analyst can see, like the app's own patient policy.
        private static readonly (string Table, string Columns, string Policy)[] BaseColumns =
        [
            ("registration.arrival", "id, site_id, patient_id, token_day, arrived_at, mode_of_arrival, validation_flags, is_training", SiteOnly),
            ("registration.patient", "id, sex, birth_date, age_estimate_years", "id in (select a.patient_id from registration.arrival a)"),
            ("triage.triage", "arrival_id, site_id, seq, clinical_at, vitals_complete, validation_flags, confirmed_zone, offline", SiteOnly),
            ("triage.disposition", "arrival_id, site_id, kind", SiteOnly),
            ("ai.protocol_question", "site_id, asked_at, outcome, refusal, cache_hit, retrieved, cited, duration_ms", SiteOnly),
            ("analytics.pilot", "site_id, starts_on, ends_on", SiteOnly),
            ("analytics.pilot_incident", "site_id, kind, started_at, ended_at, summary", SiteOnly),
        ];

        private static readonly string[] Views = ["analytics.visit", "analytics.incident", "analytics.protocol_question"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // inputs holds free text (other complaint, drug allergy): the analyst never reads it, only whether all 5 vitals
            // are numbers, kept in a stored column on the triage row ("not measured" counts as missing, as in ADR 0030).
            migrationBuilder.Sql("""
                alter table triage.triage add column vitals_complete boolean generated always as (
                  coalesce(jsonb_typeof(inputs -> 'respiratoryRate') = 'number' and jsonb_typeof(inputs -> 'spo2') = 'number'
                    and jsonb_typeof(inputs -> 'heartRate') = 'number' and jsonb_typeof(inputs -> 'systolicBp') = 'number'
                    and jsonb_typeof(inputs -> 'temperatureC') = 'number', false)) stored;
                """);
            migrationBuilder.Sql("create schema analytics;");
            migrationBuilder.GrantSchemaToRuntimeRoles("analytics");
            migrationBuilder.Sql("""
                create table analytics.pilot (
                  site_id uuid primary key,
                  starts_on date not null,
                  ends_on date not null,
                  constraint ck_pilot_dates check (ends_on >= starts_on));

                create table analytics.pilot_incident (
                  site_id uuid not null,
                  kind text not null,
                  started_at timestamptz not null,
                  ended_at timestamptz not null,
                  summary text not null,
                  primary key (site_id, kind, started_at),
                  constraint ck_pilot_incident_times check (ended_at >= started_at));
                """);
            migrationBuilder.EnableSiteIsolation("analytics", "pilot");
            migrationBuilder.EnableSiteIsolation("analytics", "pilot_incident");

            // Week n of a pilot is days 7(n-1)..7n-1 from its start; outside the pilot's dates there is no week.
            static string Week(string day) => $"case when {day} between p.starts_on and p.ends_on then ({day} - p.starts_on) / 7 + 1 end";
            migrationBuilder.Sql($"""
                -- One row per arrival; no name, phone, address, UHID, patient or staff id. Shifts: day 08-14, evening 14-20,
                -- night 20-08 (shift_day is the day the shift began). Flags are the rows' own validation flags (ADR 0030).
                create view analytics.visit with (security_invoker = true) as
                select {Week("a.token_day")} as pilot_week,
                       a.token_day as day,
                       case when h.hour < 8 or h.hour >= 20 then 'night' when h.hour < 14 then 'day' else 'evening' end as shift,
                       case when h.hour < 8 then h.local_day - 1 else h.local_day end as shift_day,
                       h.hour as arrival_hour,
                       a.mode_of_arrival,
                       pt.sex,
                       case when g.age is null then null when g.age >= 90 then '90+' else (g.age / 10 * 10) || '-' || (g.age / 10 * 10 + 9) end as age_band,
                       'possible_duplicate' = any (a.validation_flags) as is_duplicate,
                       'register_import' = any (a.validation_flags) as register_import,
                       coalesce('paper_keyed' = any (t.validation_flags), false) as paper_keyed,
                       coalesce(not ('paper_keyed' = any (t.validation_flags)), false) as triaged_in_app,
                       t.confirmed_zone as zone,
                       t.vitals_complete,
                       round(extract(epoch from t.clinical_at - a.arrived_at) / 60, 2) as triage_minutes,
                       coalesce('late_entry' = any (t.validation_flags), false) as late_entry,
                       coalesce('triage_time_missing' = any (t.validation_flags), false) as triage_time_missing,
                       coalesce(t.offline, false) as offline,
                       coalesce('range_warning' = any (t.validation_flags), false) as range_warning,
                       coalesce('sync_conflict' = any (t.validation_flags), false) as sync_conflict,
                       d.kind as disposition
                  from registration.arrival a
                  join registration.patient pt on pt.id = a.patient_id
                  left join analytics.pilot p on p.site_id = a.site_id
                  cross join lateral (select extract(hour from a.arrived_at at time zone {Ist})::int as hour,
                                             (a.arrived_at at time zone {Ist})::date as local_day) h
                  cross join lateral (select coalesce(extract(year from age(a.token_day, pt.birth_date))::int, pt.age_estimate_years) as age) g
                  left join lateral (select tt.arrival_id, tt.clinical_at, tt.vitals_complete, tt.validation_flags, tt.confirmed_zone, tt.offline
                                       from triage.triage tt where tt.site_id = a.site_id and tt.arrival_id = a.id order by tt.seq desc limit 1) t on true
                  left join triage.disposition d on d.arrival_id = a.id
                 where not a.is_training;

                create view analytics.incident with (security_invoker = true) as
                select {Week("(i.started_at at time zone " + Ist + ")::date")} as pilot_week,
                       (i.started_at at time zone {Ist})::date as day,
                       i.kind,
                       i.started_at,
                       i.ended_at,
                       (extract(epoch from i.ended_at - i.started_at) / 60)::int as minutes,
                       i.summary
                  from analytics.pilot_incident i
                  left join analytics.pilot p on p.site_id = i.site_id;

                -- The protocol assistant's question log without who asked or what (ADR 0031 keeps no question text either).
                create view analytics.protocol_question with (security_invoker = true) as
                select {Week("(q.asked_at at time zone " + Ist + ")::date")} as pilot_week,
                       (q.asked_at at time zone {Ist})::date as day,
                       extract(hour from q.asked_at at time zone {Ist})::int as asked_hour,
                       q.outcome,
                       q.refusal,
                       q.cache_hit,
                       cardinality(q.retrieved) as retrieved,
                       cardinality(q.cited) as cited,
                       q.duration_ms
                  from ai.protocol_question q
                  left join analytics.pilot p on p.site_id = q.site_id;
                """);

            var grants = new List<string> { $"grant usage on schema analytics, registration, triage, ai to {AnalystRole}" };
            grants.AddRange(Views.Select(v => $"grant select on {v} to {AnalystRole}"));
            foreach (var (table, columns, policy) in BaseColumns)
            {
                grants.Add($"grant select ({columns}) on {table} to {AnalystRole}");
                grants.Add($"create policy analyst_read on {table} for select to {AnalystRole} using ({policy})");
            }

            migrationBuilder.Sql(IfAnalystExists(grants));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            var revokes = new List<string>();
            foreach (var (table, _, _) in BaseColumns.Where(b => !b.Table.StartsWith("analytics.", StringComparison.Ordinal)))
            {
                revokes.Add($"revoke select on {table} from {AnalystRole}");
                revokes.Add($"drop policy if exists analyst_read on {table}");
            }

            revokes.Add($"revoke usage on schema registration, triage, ai from {AnalystRole}");
            migrationBuilder.Sql(IfAnalystExists(revokes));
            migrationBuilder.Sql("drop schema analytics cascade;");
            migrationBuilder.Sql("alter table triage.triage drop column vitals_complete;");
        }

        // A database made before the analyst role existed (an old local volume: the init script runs on first start only)
        // migrates without the analyst's grants, so the data assistant cannot read anything there: it fails closed. To fix such
        // a database: create the role, migrate Research down (its table is in this schema), then the Ai module down to the
        // migration before this one, then Ai up and Research up.
        // (Locally it is simpler to reset the volume: docker compose down -v.)
        private static string IfAnalystExists(IEnumerable<string> statements) => $"""
            do $do$
            begin
              if not exists (select from pg_roles where rolname = '{AnalystRole}') then
                raise warning 'Role {AnalystRole} is missing: the data assistant gets no access. Create the role, then migrate the Research module down, the Ai module down past DataAssistantViews, and both up again, Ai first (or reset a local volume).';
                return;
              end if;
            {string.Concat(statements.Select(s => $"  execute '{s.Replace("'", "''", StringComparison.Ordinal)}';\n"))}end
            $do$;
            """;
    }
}
