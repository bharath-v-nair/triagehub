using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>
/// <c>registration.patient</c> has no <c>site_id</c> (one person across sites), so the generic policy-coverage test does
/// not see it. It is protected as the data model says (ADR 0015 B9): rows are visible only through an arrival at the
/// user's site, and an exact UHID / phone lookup goes through one security-definer function that returns masked fields.
/// </summary>
public sealed class PatientIsolationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly Guid Site1 = Seed.Site1;
    private static readonly Guid Site2 = Seed.Site2;
    private readonly Guid _at1 = Guid.CreateVersion7();
    private readonly Guid _at2 = Guid.CreateVersion7();
    private readonly Guid _nowhere = Guid.CreateVersion7();
    private TestDatabase _database = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await postgres.CreateDatabaseAsync("patient_isolation", migrateAndSeed: true);
        foreach (var (id, site, uhid, phone) in new[] { (_at1, Site1, "SYN-P-1", "00000 11111"), (_at2, Site2, "SYN-P-2", "00000 22222"), (_nowhere, (Guid?)null, "SYN-P-3", "00000 33333") })
        {
            await Sql.ExecuteAsync(_database.Superuser, $"""
                insert into registration.patient (id, uhid, name, sex, age_estimate_years, phone, address, is_unknown, created_at)
                values ('{id}', '{uhid}', 'Rama Nair', 'male', 47, '{phone}', 'Synthetic Street', false, now());
                {(site is null ? "" : $"""
                insert into registration.arrival (id, site_id, patient_id, token, token_day, arrived_at, received_at, mode_of_arrival, created_at)
                values ('{Guid.CreateVersion7()}', '{site}', '{id}', '001', current_date, now(), now(), 'walk_in', now());
                """)}
                """);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task<long> CountAsync(string role, params (string, string)[] scope) =>
        Sql.ScalarAsync<long>(role, "select count(*) from registration.patient", scope);

    [Fact]
    public async Task A_site_sees_only_patients_with_an_arrival_there()
    {
        Assert.Equal(1, await CountAsync(_database.App, Sql.SiteScope(Site1)));
        Assert.Equal(1, await CountAsync(_database.App, Sql.SiteScope(Site2)));
        Assert.Equal(1, await Sql.ScalarAsync<long>(_database.App, $"select count(*) from registration.patient where id = '{_at1}'", Sql.SiteScope(Site1)));
        Assert.Equal(0, await Sql.ScalarAsync<long>(_database.App, $"select count(*) from registration.patient where id in ('{_at2}', '{_nowhere}')", Sql.SiteScope(Site1)));
    }

    [Fact]
    public async Task Without_a_scope_or_with_an_unknown_one_no_patient_is_visible()
    {
        Assert.Equal(0, await CountAsync(_database.App));
        Assert.Equal(0, await CountAsync(_database.App, ("app.scope", "bogus"), ("app.site_id", Site1.ToString())));
        Assert.Equal(0, await CountAsync(_database.App, ("app.scope", "site"), ("app.site_id", "")));
    }

    [Fact]
    public async Task Central_roles_read_patients_with_any_arrival_but_cannot_write()
    {
        Assert.Equal(2, await CountAsync(_database.App, ("app.scope", "all")));
        var insert = await Assert.ThrowsAsync<PostgresException>(() => InsertPatientAsync(("app.scope", "all")));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, insert.SqlState);
        Assert.Equal(0, await Sql.ScalarAsync<long>(_database.App, $"with u as (update registration.patient set name = 'X' where id = '{_at1}' returning 1) select count(*) from u", ("app.scope", "all")));
    }

    [Fact]
    public async Task A_site_can_add_a_patient_but_cannot_change_or_delete_another_sites()
    {
        Assert.Equal(1, await InsertPatientAsync(Sql.SiteScope(Site1)));
        Assert.Equal(1, await Sql.ScalarAsync<long>(_database.App, $"with u as (update registration.patient set name = 'Y' where id = '{_at1}' returning 1) select count(*) from u", Sql.SiteScope(Site1)));
        Assert.Equal(0, await Sql.ScalarAsync<long>(_database.App, $"with u as (update registration.patient set name = 'Y' where id = '{_at2}' returning 1) select count(*) from u", Sql.SiteScope(Site1)));
        Assert.Equal(0, await Sql.ScalarAsync<long>(_database.App, $"with d as (delete from registration.patient where id = '{_at2}' returning 1) select count(*) from d", Sql.SiteScope(Site1)));
    }

    [Fact]
    public async Task The_exact_lookup_returns_masked_fields_across_sites_and_nothing_for_a_partial_key()
    {
        var row = await Sql.ScalarAsync<string>(_database.App,
            "select initials || '/' || sex || '/' || age_years || '/' || has_phone from registration.find_patient_exact('syn-p-2', null)", Sql.SiteScope(Site1));
        var byPhone = await Sql.ScalarAsync<long>(_database.App, "select count(*) from registration.find_patient_exact(null, '0000022222')", Sql.SiteScope(Site1));
        var partial = await Sql.ScalarAsync<long>(_database.App, "select count(*) from registration.find_patient_exact('SYN-P', '22222')", Sql.SiteScope(Site1));
        var unscoped = await Sql.ScalarAsync<long>(_database.App, "select count(*) from registration.find_patient_exact('SYN-P-2', null)");

        Assert.Equal("R. N./male/47/true", row);
        Assert.Equal(1, byPhone);
        Assert.Equal(0, partial);
        Assert.Equal(0, unscoped);
    }

    [Fact]
    public async Task The_lookup_function_exposes_no_name_phone_or_address_column()
    {
        var columns = await Sql.ScalarAsync<string>(_database.Superuser,
            "select string_agg(a, ',') from pg_proc, unnest(proargnames) as a where proname = 'find_patient_exact' and a not like 'p\\_%'");
        var privileges = await Sql.ScalarAsync<bool>(_database.Superuser,
            "select not has_function_privilege('public', 'registration.find_patient_exact(text, text)', 'execute')");

        Assert.DoesNotContain("name", columns.Split(','));
        Assert.DoesNotContain("phone", columns.Split(','));
        Assert.DoesNotContain("address", columns.Split(','));
        Assert.True(privileges);
    }

    [Fact]
    public async Task The_new_tables_are_in_the_policy_coverage_test_or_covered_here()
    {
        var tables = await Sql.ScalarAsync<string>(_database.Superuser, """
            select string_agg(c.relname || ':' || c.relrowsecurity || ':' || c.relforcerowsecurity, ',' order by c.relname)
              from pg_class c join pg_namespace n on n.oid = c.relnamespace
             where n.nspname = 'registration' and c.relkind = 'r' and c.relname not like '\_\_%'
            """);

        Assert.Equal("arrival:true:true,patient:true:true,patient_identity_link:true:true,token_counter:true:true", tables);
    }

    /// <summary>A plain insert (no RETURNING, which would also need the select policy), rolled back; returns the rows inserted.</summary>
    private async Task<int> InsertPatientAsync(params (string Name, string Value)[] settings)
    {
        await using var connection = new NpgsqlConnection(_database.App);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        foreach (var (name, value) in settings)
        {
            await using var set = new NpgsqlCommand("select set_config($1, $2, true)", connection, transaction) { Parameters = { new() { Value = name }, new() { Value = value } } };
            await set.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var insert = new NpgsqlCommand(
            $"insert into registration.patient (id, name, sex, age_estimate_years, is_unknown, created_at) values ('{Guid.CreateVersion7()}', 'New Person', 'male', 30, false, now())", connection, transaction);
        return await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
