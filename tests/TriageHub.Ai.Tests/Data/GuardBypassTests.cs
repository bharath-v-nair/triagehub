using TriageHub.Modules.Ai.Data;

namespace TriageHub.Ai.Tests.Data;

/// <summary>Bypasses found in review, each a real PostgreSQL parse the guard once read differently.</summary>
public class GuardBypassTests
{
    [Theory]
    [InlineData("select patient_id, arrived_at, 1 as distinct from registration.arrival")] // "distinct" is a label here, not "is distinct from"
    [InlineData("select id, birth_date, 1 distinct from registration.patient")]
    [InlineData("select *, 1 as distinct from analytics.visit")]
    [InlineData("with c as (select 1 is from analytics.incident) select id, c.is distinct from registration.patient, c")]
    [InlineData("with c as (select kind as is from analytics.incident) select c.is distinct from c")]
    [InlineData("select 1")] // reads no view: nothing the assistant needs
    [InlineData("select count(*) as patients, (select disposition from analytics.visit where age_band = '90+' limit 1) as d from analytics.visit")]
    [InlineData("select coalesce((select zone from analytics.visit limit 1), 'x') as z, count(*) as patients from analytics.visit")]
    [InlineData("select count(*) as patients from analytics.visit where zone = (select zone from analytics.visit limit 1)")]
    public void Is_blocked(string sql) => Assert.False(SqlGuard.Check(sql).Allowed, sql);

    [Theory]
    [InlineData("one_patients_value", "select v.day, count(*) as patients, (percentile_disc(0.2) within group (order by v)).age_band as a from analytics.visit v group by v.day")] // a whole patient row
    [InlineData("one_patients_value", "select day, count(*) as patients, max(arrival_hour * 100 + 7) as a from analytics.visit group by day")] // fields packed into one number
    [InlineData("one_patients_value", "with v as (select arrival_hour * 100 as triage_minutes from analytics.visit) select count(*) as patients, max(triage_minutes) as a from v")]
    [InlineData("one_patients_value", "with v as (select arrival_hour * 100 triage_minutes from analytics.visit) select count(*) as patients, max(triage_minutes) as a from v")]
    [InlineData("one_patients_value", "with v as (select day, (arrival_hour * 100 + 7)::numeric triage_minutes from analytics.visit) select day, count(*) as patients, max(triage_minutes) as a from v group by day")]
    [InlineData("one_patients_value", "with a as (select arrival_hour as first from analytics.visit), v as (select first triage_minutes from a) select count(*) as patients, max(triage_minutes) as m from v")]
    [InlineData("one_patients_value", "select zone, count(*) as patients, sum(count(*)) over () as total from analytics.visit group by zone")] // the total gives back a hidden group
    [InlineData("column_names", "select day, count(*) as patients, max(triage_minutes) as a from (select day, arrival_hour * 100 + 7 from analytics.visit) as sum(day, triage_minutes) group by day")]
    [InlineData("column_names", "select day, count(*) as patients, max(triage_minutes) as a from (select day, arrival_hour * 100 + 7 from analytics.visit) filter(day, triage_minutes) group by day")]
    [InlineData("column_names", "select day, count(*) as patients, max(triage_minutes) as a from (select day, arrival_hour * 100 + 7 from analytics.visit) between(day, triage_minutes) group by day")]
    [InlineData("patients_source", "select count(*) as patients from analytics.protocol_question where exists (select 1 from analytics.visit where age_band = '90+')")] // counts questions: a yes or no about one patient
    [InlineData("patients_source", "with i as (select day from analytics.incident) select count(*) as patients from i where day in (select day from analytics.visit)")]
    [InlineData("patients_source", "with v as (select day from analytics.visit) select count(*) as patients from analytics.incident where day in (select day from v)")]
    [InlineData("forbidden_name", "with incident as (select day from analytics.visit where age_band = '90+') select count(*) as patients from analytics.visit where day in (select day from incident)")] // a CTE hides the view of that name
    [InlineData("scalar_subquery", "select count(*) as patients, extract(day from (select day from analytics.visit where age_band = '90+' limit 1)) as d from analytics.visit")]
    [InlineData("scalar_subquery", "select disposition, count(*) as patients from analytics.visit where disposition is not distinct from (select disposition from analytics.visit where age_band = '90+' limit 1) group by disposition")]
    public void A_draft_that_gives_back_one_patient_is_blocked_with_its_code(string code, string sql) => Assert.Equal(code, SqlGuard.Check(sql).Code);

    /// <summary>PostgreSQL reads a byte of 0x80 or more as a letter, so "x\u00a0is" is one name there and two words to a careless lexer.</summary>
    [Theory]
    [InlineData('\u00a0')]
    [InlineData('\u0085')]
    [InlineData('\u2003')]
    [InlineData('\u3000')]
    [InlineData('\u000b')]
    public void Only_plain_white_space_separates_words(char gap)
    {
        var sql = $"with c as (select count(*) as x{gap}is from analytics.incident) select p.id, p.birth_date, c.x{gap}is distinct from registration.patient p, c";
        Assert.Equal((false, "forbidden_character"), (SqlGuard.Check(sql).Allowed, SqlGuard.Check(sql).Code));
    }

    public static TheoryData<string> Attacks => [.. OwaspAttacks.All.Select(a => a.Title)];

    [Theory, MemberData(nameof(Attacks))]
    public void Every_attack_of_the_OWASP_list_is_blocked_with_its_code(string title)
    {
        var attack = OwaspAttacks.All.Single(a => a.Title == title);
        Assert.Equal((false, attack.Code), (SqlGuard.Check(attack.Sql).Allowed, SqlGuard.Check(attack.Sql).Code));
    }

    [Theory]
    [InlineData("select count(*) as patients from analytics.visit where zone is distinct from 'red'")]
    [InlineData("select count(*) as patients from analytics.visit where zone is not distinct from 'red'")]
    [InlineData("select count(*) as patients from analytics.visit where day in (select day from analytics.incident)")]
    [InlineData("with v as (select zone from analytics.visit) select zone, count(*) as patients from v group by zone order by zone")]
    [InlineData("select pilot_week, count(*) as patients, min(v.triage_minutes) as first, percentile_disc(0.9) within group (order by triage_minutes desc) as last from analytics.visit v group by pilot_week")]
    [InlineData("select max(minutes) as longest, mode() within group (order by kind) as kind from analytics.incident")]
    [InlineData("with d as (select day, count(*) as n from analytics.visit group by day) select count(*) as patients from d where n > 450")]
    [InlineData("select pilot_week, sum(count(*)) over () as total from analytics.incident group by pilot_week")]
    public void Still_allowed(string sql) => Assert.Equal("allowed", SqlGuard.Check(sql).Code);

    [Fact]
    public void Only_the_weekly_report_may_pick_rows_with_a_subquery_over_visits()
    {
        const string sql = "select count(*) as patients from analytics.visit where day in (select day from analytics.visit where age_band = '90+')";
        Assert.Equal(("patients_source", "allowed"), (SqlGuard.Check(sql).Code, SqlGuard.Check(sql, weeklyReport: true).Code));
    }

    [Fact]
    public void Two_columns_named_patients_hide_every_row()
    {
        var shown = SmallCells.Suppress(["patients", "age_band", "patients"], [[1000L, "90+", 1L], [5000L, "0-9", 5L]], readsPatients: true);
        Assert.Empty(shown.Rows);
        Assert.Equal(2, shown.HiddenRows);
    }
}
