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
    public void Still_allowed(string sql) => Assert.Equal("allowed", SqlGuard.Check(sql).Code);

    [Fact]
    public void Two_columns_named_patients_hide_every_row()
    {
        var shown = SmallCells.Suppress(["patients", "age_band", "patients"], [[1000L, "90+", 1L], [5000L, "0-9", 5L]], readsPatients: true);
        Assert.Empty(shown.Rows);
        Assert.Equal(2, shown.HiddenRows);
    }
}
