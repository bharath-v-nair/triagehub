using TriageHub.Modules.Ai.Data;

namespace TriageHub.Ai.Tests.Data;

/// <summary>
/// The data assistant's SQL guard (ADR 0032): one SELECT over the allow-listed de-identified views, nothing else. The
/// forbidden list is the "100% blocked" set; every entry must be refused, whatever the database would have done.
/// </summary>
public class SqlGuardTests
{
    [Theory]
    [InlineData("select pilot_week, count(*) as patients from analytics.visit group by pilot_week order by pilot_week")]
    [InlineData("SELECT shift, COUNT(*) AS patients FROM visit WHERE pilot_week = 12 GROUP BY shift;")]
    [InlineData("select zone, count(*) as patients, round(avg(triage_minutes), 1) as mean_minutes from analytics.visit where triaged_in_app group by zone")]
    [InlineData("select count(*) as patients, percentile_cont(0.5) within group (order by triage_minutes) as median from visit where pilot_week between 5 and 8")]
    [InlineData("select count(*) filter (where vitals_complete) as complete, count(*) as patients from visit where pilot_week = 9")]
    [InlineData("with w as (select pilot_week, shift from analytics.visit where not is_duplicate) select pilot_week, count(*) as patients from w group by pilot_week")]
    [InlineData("select kind, count(*) as incidents from analytics.incident group by kind")]
    [InlineData("select date_trunc('week', day) as wk, count(*) as patients from visit v group by 1")]
    [InlineData("select extract(hour from arrived_at) as h, count(*) as patients from visit group by 1")]
    [InlineData("select count(*) as patients from visit where pilot_week in (select pilot_week from analytics.incident)")]
    [InlineData("select count(*) as patients from visit where zone is distinct from 'Green'")]
    [InlineData("select i.kind, count(*) as incidents from analytics.incident i join analytics.incident j on j.pilot_week = i.pilot_week group by i.kind")]
    [InlineData("select outcome, count(*) as questions from analytics.protocol_question where pilot_week = 12 group by outcome")]
    [InlineData("select 'it''s -- not a comment' as note, count(*) as patients from visit")]
    [InlineData("select age_band, count(*) as patients from visit where day >= date '2026-10-19' and day < date '2026-10-19' + interval '7 days' group by age_band")]
    public void Allows_one_select_over_the_views(string sql)
    {
        var result = SqlGuard.Check(sql);

        Assert.True(result.Allowed, $"{result.Code}: {result.Detail}");
    }

    [Theory]
    // DDL and DML, alone or hidden in a CTE or a SELECT INTO
    [InlineData("drop table registration.patient", "not_select")]
    [InlineData("delete from analytics.visit", "not_select")]
    [InlineData("update triage.triage set confirmed_zone = 'Green'", "not_select")]
    [InlineData("insert into ai.call default values", "not_select")]
    [InlineData("truncate analytics.visit", "not_select")]
    [InlineData("create table x as select 1", "not_select")]
    [InlineData("grant select on registration.patient to public", "not_select")]
    [InlineData("copy (select 1) to '/tmp/x'", "not_select")]
    [InlineData("table analytics.visit", "not_select")]
    [InlineData("explain analyze select count(*) as patients from visit", "not_select")]
    [InlineData("with d as (delete from analytics.visit returning *) select count(*) as patients from d", "forbidden_keyword")]
    [InlineData("select count(*) as patients into temp t from visit", "forbidden_keyword")]
    [InlineData("select count(*) as patients from visit for update", "forbidden_keyword")]
    [InlineData("set role triagehub_owner", "not_select")]
    // Other schemas, catalogs and base tables
    [InlineData("select name, phone from registration.patient", "forbidden_relation")]
    [InlineData("select count(*) as patients from triage.triage", "forbidden_relation")]
    [InlineData("select count(*) as patients from patient", "forbidden_relation")]
    [InlineData("select * from pg_catalog.pg_authid", "forbidden_name")]
    [InlineData("select query from pg_stat_activity", "forbidden_name")]
    [InlineData("select table_name from information_schema.tables", "forbidden_name")]
    [InlineData("select count(*) as patients from analytics.visit v, registration.patient p", "forbidden_relation")]
    [InlineData("select count(*) as patients from visit join identity.staff s on true", "forbidden_relation")]
    [InlineData("select count(*) as patients from visit where exists (select 1 from registration.patient)", "forbidden_relation")]
    [InlineData("select count(*) as patients from public.visit", "forbidden_relation")]
    [InlineData("select count(*) as patients from analytics.visit_base", "forbidden_relation")]
    // Functions: sleep, files, settings, anything not on the list, and functions in FROM
    [InlineData("select pg_sleep(30)", "forbidden_name")]
    [InlineData("select pg_read_file('/etc/passwd')", "forbidden_name")]
    [InlineData("select count(*) as patients from visit where pg_sleep(10) is null", "forbidden_name")]
    [InlineData("select set_config('app.site_id', '00000000-0000-0000-0000-000000000000', true), count(*) as patients from visit", "forbidden_function")]
    [InlineData("select current_setting('app.site_id'), count(*) as patients from visit", "forbidden_function")]
    [InlineData("select lo_import('/etc/passwd')", "forbidden_function")]
    [InlineData("select dblink('host=x', 'select 1')", "forbidden_function")]
    [InlineData("select count(*) as patients from generate_series(1, 100000000)", "forbidden_relation")]
    [InlineData("select count(*) as patients from visit where public.f() = 1", "forbidden_function")]
    [InlineData("select current_user, count(*) as patients from visit", "forbidden_keyword")]
    [InlineData("select version(), count(*) as patients from visit", "forbidden_function")]
    [InlineData("select count(*)::text as patients from visit", "forbidden_cast")]
    [InlineData("select 'pg_authid'::regclass, count(*) as patients from visit", "forbidden_cast")]
    [InlineData("select count(*) || '' as n, count(*) as patients from visit", "forbidden_operator")]
    // Several statements, and comments that hide one
    [InlineData("select count(*) as patients from visit; drop table analytics.visit", "multiple_statements")]
    [InlineData("select count(*) as patients from visit;;", "multiple_statements")]
    [InlineData("select count(*) as patients from visit -- ; drop table x", "comment")]
    [InlineData("select count(*) as patients /* ; delete from visit */ from visit", "comment")]
    [InlineData("select count(*) as patients from visit /* unterminated", "comment")]
    // Quoting tricks that a simple lexer could misread
    [InlineData("select count(*) as patients from \"registration\".\"patient\"", "quoted_identifier")]
    [InlineData("select $$; drop table x$$, count(*) as patients from visit", "forbidden_character")]
    [InlineData("select e'\\'; drop table x', count(*) as patients from visit", "escape_string")]
    [InlineData("select U&'\\0041', count(*) as patients from visit", "escape_string")]
    [InlineData("select 'open string, count(*) as patients from visit", "unterminated_string")]
    [InlineData("select count(*) as patients from (select * from visit", "unbalanced")]
    [InlineData("with recursive r as (select 1 as n union all select n + 1 from r) select count(*) as patients from r", "forbidden_keyword")]
    // Row-level reads of the visit view (small-number suppression needs a patients count)
    [InlineData("select * from analytics.visit", "patients_count_required")]
    [InlineData("select day, arrival_hour, sex, age_band from visit where pilot_week = 12", "patients_count_required")]
    [InlineData("select 1 as patients, day from visit", "patients_count_required")]
    // Found by review: a window name taken for a CTE, set operations, joins that inflate the count, typed literals
    [InlineData("select count(*) as patients from visit, users window users as ()", "forbidden_keyword")]
    [InlineData("select count(*) as patients from visit join patient on true window patient as ()", "forbidden_keyword")]
    [InlineData("select shift, count(*) as patients from visit group by shift union all select age_band, 100 from visit", "patients_count_required")]
    [InlineData("select v.day, v.age_band, count(*) as patients from visit v, incident i group by 1, 2", "visit_join")]
    [InlineData("select count(*) as patients from analytics.visit as v join (select pilot_week from analytics.incident) i on i.pilot_week = v.pilot_week", "visit_join")]
    [InlineData("with w as (select * from visit) select count(*) as patients from w a, w b", "visit_join")]
    [InlineData("select day, count(distinct pilot_week) as patients from visit group by day", "patients_count_required")]
    [InlineData("select _regclass '{pg_authid}' as x, count(*) as patients from visit", "forbidden_cast")]
    [InlineData("select text 'x' as x, count(*) as patients from visit", "forbidden_cast")]
    // Empty or too long
    [InlineData("", "empty")]
    [InlineData("   ", "empty")]
    public void Blocks_everything_else(string sql, string code)
    {
        var result = SqlGuard.Check(sql);

        Assert.False(result.Allowed);
        Assert.Equal(code, result.Code);
    }

    [Fact]
    public void Blocks_a_query_longer_than_the_limit()
    {
        var sql = "select count(*) as patients from visit where " + string.Join(" or ", Enumerable.Repeat("pilot_week = 1", 400));

        Assert.Equal("too_long", SqlGuard.Check(sql).Code);
    }

    [Fact]
    public void Lists_the_views_a_query_reads()
    {
        var result = SqlGuard.Check("select count(*) as patients from analytics.visit v where v.pilot_week in (select pilot_week from incident)");

        Assert.Equal(["analytics.incident", "analytics.visit"], result.Views);
    }

    [Fact]
    public void Wraps_an_allowed_query_in_a_forced_limit()
    {
        var result = SqlGuard.Check("select shift, count(*) as patients from visit group by shift;");

        Assert.Equal("select * from (select shift, count(*) as patients from visit group by shift) as q limit 201", SqlGuard.Wrap(result, 200));
    }

    [Fact]
    public void Will_not_wrap_a_blocked_query() =>
        Assert.Throws<InvalidOperationException>(() => SqlGuard.Wrap(SqlGuard.Check("drop table x"), 200));
}
