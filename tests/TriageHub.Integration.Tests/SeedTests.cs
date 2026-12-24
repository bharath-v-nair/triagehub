namespace TriageHub.Integration.Tests;

/// <summary>The minimal deterministic seed: 7 sites, staff with roles, devices; synthetic only and safe to re-run.</summary>
public class SeedTests(PostgresFixture postgres)
{
    private static readonly (string, string) System = ("app.scope", "system");

    [Fact]
    public async Task Seed_has_seven_sites_with_staff_and_one_device_of_each_kind()
    {
        Assert.Equal((long)Seed.Sites, await Sql.CountAsync(postgres.SystemConnectionString, "trial.site", System));
        Assert.Equal(1L, await Sql.CountAsync(postgres.SystemConnectionString, "trial.site where is_lead", System));

        var sitesMissingADevice = await Sql.ScalarAsync<long>(postgres.SystemConnectionString, """
            select count(*) from trial.site s, unnest(array['tablet', 'desk', 'workstation', 'display']) as kind
             where not exists (select 1 from identity.device d where d.site_id = s.id and d.kind = kind)
            """, System);
        var sitesMissingARole = await Sql.ScalarAsync<long>(postgres.SystemConnectionString, """
            select count(*) from trial.site s, unnest(array['DEO', 'Nurse', 'Doctor', 'HospitalManager']) as role
             where not exists (select 1 from identity.staff_role r where r.site_id = s.id and r.role = role)
            """, System);

        Assert.Equal(0L, sitesMissingADevice);
        Assert.Equal(0L, sitesMissingARole);
    }

    [Fact]
    public async Task Seed_is_deterministic_and_safe_to_rerun()
    {
        var before = await FingerprintAsync();

        await Seed.LoadAsync(postgres.SystemConnectionString);

        Assert.Equal(before, await FingerprintAsync());
        Assert.Equal(Seed.Site1, await Sql.ScalarAsync<Guid>(postgres.SystemConnectionString, "select id from trial.site where code = 'S01'", System));
    }

    [Fact]
    public async Task Seed_staff_have_no_real_looking_names()
    {
        // Seeded staff are named by role and site only (data-model.md, synthetic data rules).
        var named = await Sql.ScalarAsync<long>(postgres.SystemConnectionString,
            "select count(*) from identity.staff where display_name !~ '^(DEO|Nurse|Doctor|Manager|Coordinator|Admin|Analyst|Biostatistician|PI|Architect) (S0[1-7]|central)$'", System);

        Assert.Equal(0L, named);
    }

    private Task<string> FingerprintAsync() => Sql.ScalarAsync<string>(postgres.SystemConnectionString, """
        select md5(string_agg(row_text, ',' order by row_text)) from (
            select s::text as row_text from trial.site s
            union all select (st.id, st.user_name, st.display_name, st.is_active)::text from identity.staff st
            union all select (r.id, r.staff_id, r.role, r.site_id)::text from identity.staff_role r
            union all select (d.id, d.site_id, d.kind, d.label)::text from identity.device d
            union all select c::text from trial.schedule_change c
        ) as rows
        """, System);
}
