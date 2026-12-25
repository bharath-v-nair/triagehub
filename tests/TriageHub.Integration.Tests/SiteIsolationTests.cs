using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>ADR 0006, ADR 0015 S7, N19: row-level security on every site-scoped table, forced and fail-closed.</summary>
public class SiteIsolationTests(PostgresFixture postgres)
{
    private const string Device = "identity.device";

    [Fact]
    public async Task Every_table_with_a_site_id_has_forced_row_level_security_and_both_policies()
    {
        const string sql = """
            select n.nspname || '.' || c.relname as name, c.relrowsecurity, c.relforcerowsecurity,
                   pg_get_userbyid(c.relowner) as owner,
                   array(select p.polname from pg_policy p where p.polrelid = c.oid and p.polname <> 'analyst_read' order by p.polname) as policies,
                   (select coalesce(bool_and(r = any (array['triagehub_app', 'triagehub_system']::name[])
                                             -- ADR 0032: the data assistant's role, read only, through its own policy
                                             or (r = 'triagehub_analyst' and p.polname = 'analyst_read' and p.polcmd = 'r')
                                             -- ADR 0038: the audit chain's functions run as the owner and read the log
                                             or (r = 'triagehub_owner' and p.polname = 'audit_chain_read' and p.polcmd = 'r'
                                                 and c.oid = 'audit.audit_log'::regclass)
                                             -- ADR 0049: "has this person a role elsewhere" is answered with the owner's eyes
                                             or (r = 'triagehub_owner' and p.polname = 'owner_read' and p.polcmd = 'r'
                                                 and c.oid = 'identity.staff_role'::regclass)), false)
                      from pg_policy p, unnest(p.polroles) as role_oid, lateral (select coalesce(pg_get_userbyid(role_oid), 'public') as r) as roles
                     where p.polrelid = c.oid and role_oid <> 0) as runtime_roles_only,
                   (select count(*) from pg_policy p where p.polrelid = c.oid and 0 = any (p.polroles)) as public_policies
              from pg_class c
              join pg_namespace n on n.oid = c.relnamespace
             where c.relkind in ('r', 'p')
               and n.nspname not in ('pg_catalog', 'information_schema')
               and exists (select 1 from pg_attribute a where a.attrelid = c.oid and a.attname = 'site_id' and not a.attisdropped)
             order by 1
            """;
        await using var connection = new NpgsqlConnection(postgres.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);

        var tables = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var name = reader.GetString(0);
            tables.Add(name);
            Assert.True(reader.GetBoolean(1), $"{name}: row level security is not enabled");
            Assert.True(reader.GetBoolean(2), $"{name}: row level security is not forced");
            Assert.Equal("triagehub_owner", reader.GetString(3));

            // ADR 0015 S7: the audit log has its own policy (insert only, any valid scope); every other table the site policies.
            // ADR 0038: only the log itself may also be read, by the owner role, for the hash chain.
            string[] expected = name switch
            {
                "audit.audit_log" => ["audit_chain_read", "audit_insert"],
                _ when name.StartsWith("audit.", StringComparison.Ordinal) => ["audit_insert"],
                // ADR 0049: what a hospital admin's change may not do, and a TV that waits for its code and has no hospital yet.
                "identity.staff_role" => ["hospital_deletes_none", "hospital_ends", "hospital_gives", "owner_read", "site_read", "site_write"],
                Device + "_enrolment" => ["site_read", "site_write", "waiting_screen", "waiting_screen_taken"],
                _ => ["site_read", "site_write"],
            };
            Assert.Equal(expected, reader.GetFieldValue<string[]>(4));
            Assert.True(reader.GetBoolean(5), $"{name}: a policy applies to a role that may not have it");
            Assert.Equal(0L, reader.GetInt64(6));
        }

        Assert.Contains(Device, tables);
        Assert.Contains("identity.staff_role", tables);
        Assert.Contains("platform.command_receipt", tables);
        Assert.Contains("platform.outbox", tables);
        Assert.Contains("platform.change_feed", tables);
        Assert.Contains("platform.feed_version", tables);
        Assert.Contains("audit.audit_log", tables);
        Assert.Contains("audit.audit_log_default", tables);
    }

    [Fact]
    public async Task Every_site_policy_matches_the_tested_policies_on_device()
    {
        // The behaviour tests below exercise identity.device; every other table must carry the same command,
        // roles and expressions, so a hand-written "using (true)" policy with the right name still fails here.
        var reference = await Sql.ScalarAsync<string>(postgres.OwnerConnectionString, """
            select string_agg(polname || ':' || polcmd::text, ',' order by polname) from pg_policy where polrelid = 'identity.device'::regclass
            """);
        var differing = await Sql.ScalarAsync<string>(postgres.OwnerConnectionString, """
            select coalesce(string_agg(p.polrelid::regclass || '.' || p.polname, ', '), '')
              from pg_policy p
              left join pg_policy ref on ref.polrelid = 'identity.device'::regclass and ref.polname = p.polname
             where p.polname like 'site\_%'
               and (ref.oid is null or p.polcmd <> ref.polcmd or p.polroles <> ref.polroles
                    or pg_get_expr(p.polqual, p.polrelid) is distinct from pg_get_expr(ref.polqual, ref.polrelid)
                    or pg_get_expr(p.polwithcheck, p.polrelid) is distinct from pg_get_expr(ref.polwithcheck, ref.polrelid))
            """);

        Assert.Equal("site_read:r,site_write:*", reference);
        Assert.Equal("", differing);
    }

    [Fact]
    public async Task Every_audit_partition_carries_the_tested_audit_policy()
    {
        // AuditTests exercise the policy through audit.audit_log; each partition must carry the same one.
        var differing = await Sql.ScalarAsync<string>(postgres.OwnerConnectionString, """
            select coalesce(string_agg(p.polrelid::regclass::text, ', '), '')
              from pg_policy p
              join pg_policy ref on ref.polrelid = 'audit.audit_log'::regclass and ref.polname = 'audit_insert'
             where p.polname = 'audit_insert'
               and (p.polcmd <> 'a' or p.polroles <> ref.polroles
                    or pg_get_expr(p.polwithcheck, p.polrelid) is distinct from pg_get_expr(ref.polwithcheck, ref.polrelid))
            """);
        var partitions = await Sql.ScalarAsync<long>(postgres.OwnerConnectionString, """
            select count(*) from pg_inherits i
             where i.inhparent = 'audit.audit_log'::regclass
               and not exists (select 1 from pg_policy p where p.polrelid = i.inhrelid and p.polname = 'audit_insert')
            """);

        Assert.Equal("", differing);
        Assert.Equal(0L, partitions);
    }

    [Fact]
    public async Task App_role_cannot_change_staff_records()
    {
        var update = await Assert.ThrowsAsync<PostgresException>(() =>
            Sql.ScalarAsync<int>(postgres.AppConnectionString, "update identity.staff set is_active = false returning 1", Sql.SiteScope(Seed.Site1)));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, update.SqlState);
    }

    [Fact]
    public async Task No_triagehub_role_is_a_superuser_or_bypasses_row_level_security()
    {
        var unsafeRoles = await Sql.ScalarAsync<long>(postgres.OwnerConnectionString, """
            select count(*) from pg_roles
             where rolname like 'triagehub\_%' and (rolsuper or rolbypassrls or rolcreaterole)
            """);
        var roles = await Sql.ScalarAsync<long>(postgres.OwnerConnectionString,
            "select count(*) from pg_roles where rolname in ('triagehub_owner', 'triagehub_app', 'triagehub_system', 'triagehub_analyst')");

        Assert.Equal(4L, roles);
        Assert.Equal(0L, unsafeRoles);
    }

    public static TheoryData<string, string> UnsetSettings => new()
    {
        { "", "" },                                        // nothing set in this transaction
        { "site", "" },                                    // site scope with an empty site id
        { "", Seed.Site1.ToString() },                     // a site id with no scope
        { "unknown", Seed.Site1.ToString() },              // a scope the policy does not know
        { "system", "" },                                  // system scope claimed by the app role
    };

    [Theory]
    [MemberData(nameof(UnsetSettings))]
    public async Task Unset_or_unknown_scope_denies_reads_and_writes(string scope, string siteId)
    {
        var settings = Settings(scope, siteId);

        // The rows exist: the system role sees the whole seed, so a zero below is a denial, not an empty table.
        Assert.Equal(Seed.Sites * Seed.DevicesPerSite, await Sql.CountAsync(postgres.SystemConnectionString, Device, ("app.scope", "system")));
        Assert.Equal(0L, await Sql.CountAsync(postgres.AppConnectionString, Device, settings));
        Assert.Equal(0L, await Sql.CountAsync(postgres.AppConnectionString, "identity.staff_role", settings));

        var insert = await Assert.ThrowsAsync<PostgresException>(() => InsertDeviceAsync(postgres.AppConnectionString, Seed.Site1, settings));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, insert.SqlState);
    }

    [Fact]
    public async Task System_role_without_its_scope_sees_nothing()
    {
        Assert.Equal(0L, await Sql.CountAsync(postgres.SystemConnectionString, Device));
    }

    [Fact]
    public async Task Owner_is_filtered_too()
    {
        Assert.Equal(0L, await Sql.CountAsync(postgres.OwnerConnectionString, Device, ("app.scope", "system")));
    }

    [Fact]
    public async Task Site_scope_sees_only_its_own_site()
    {
        var site1 = await Sql.ScalarAsync<long>(postgres.AppConnectionString,
            $"select count(*) from {Device} where site_id = '{Seed.Site1}'", Sql.SiteScope(Seed.Site1));
        var all = await Sql.CountAsync(postgres.AppConnectionString, Device, Sql.SiteScope(Seed.Site1));
        var otherSite = await Sql.ScalarAsync<long>(postgres.AppConnectionString,
            $"select count(*) from {Device} where site_id = '{Seed.Site2}'", Sql.SiteScope(Seed.Site1));

        Assert.Equal(Seed.DevicesPerSite, site1);
        Assert.Equal(Seed.DevicesPerSite, all);
        Assert.Equal(0L, otherSite);
    }

    [Fact]
    public async Task Site_scope_cannot_write_or_move_rows_to_another_site()
    {
        var insert = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertDeviceAsync(postgres.AppConnectionString, Seed.Site2, Sql.SiteScope(Seed.Site1)));
        var move = await Assert.ThrowsAsync<PostgresException>(() => Sql.ScalarAsync<int>(postgres.AppConnectionString,
            $"update {Device} set site_id = '{Seed.Site2}' where site_id = '{Seed.Site1}' returning 1", Sql.SiteScope(Seed.Site1)));
        var updatedElsewhere = await Sql.ScalarAsync<long>(postgres.AppConnectionString,
            $"with changed as (update {Device} set label = label where site_id = '{Seed.Site2}' returning 1) select count(*) from changed",
            Sql.SiteScope(Seed.Site1));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, insert.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, move.SqlState);
        Assert.Equal(0L, updatedElsewhere);
    }

    [Fact]
    public async Task Site_scope_can_write_its_own_site()
    {
        var inserted = await InsertDeviceAsync(postgres.AppConnectionString, Seed.Site1, Sql.SiteScope(Seed.Site1));

        Assert.Equal(1, inserted);
    }

    [Fact]
    public async Task All_sites_scope_reads_every_site_but_writes_none()
    {
        var all = await Sql.CountAsync(postgres.AppConnectionString, Device, ("app.scope", "all"));
        var insert = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertDeviceAsync(postgres.AppConnectionString, Seed.Site1, ("app.scope", "all")));

        Assert.Equal(Seed.Sites * Seed.DevicesPerSite, all);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, insert.SqlState);
    }

    [Fact]
    public async Task Scope_ends_with_the_transaction_on_a_pooled_connection()
    {
        var single = new NpgsqlConnectionStringBuilder(postgres.AppConnectionString) { MaxPoolSize = 1, ApplicationName = "scope-reuse" }.ConnectionString;

        Assert.Equal(Seed.DevicesPerSite, await Sql.CountAsync(single, Device, Sql.SiteScope(Seed.Site1)));
        Assert.Equal(0L, await Sql.CountAsync(single, Device));
    }

    [Fact]
    public async Task A_pooled_connection_used_by_one_hospital_cannot_read_that_hospitals_rows_for_the_next()
    {
        // One physical connection (pool of 1, same backend process each time): site 1 reads, then site 2 tries site 1's rows.
        var single = new NpgsqlConnectionStringBuilder(postgres.AppConnectionString) { MaxPoolSize = 1, ApplicationName = "cross-site-reuse" }.ConnectionString;
        var site1Device = $"{Device} where site_id = '{Seed.Site1}'";

        var pidForSite1 = await Sql.ScalarAsync<int>(single, "select pg_backend_pid()", Sql.SiteScope(Seed.Site1));
        Assert.Equal(Seed.DevicesPerSite, await Sql.CountAsync(single, site1Device, Sql.SiteScope(Seed.Site1)));

        var pidForSite2 = await Sql.ScalarAsync<int>(single, "select pg_backend_pid()", Sql.SiteScope(Seed.Site2));
        Assert.Equal(pidForSite1, pidForSite2);
        Assert.Equal(0L, await Sql.CountAsync(single, site1Device, Sql.SiteScope(Seed.Site2)));

        // A site 1 transaction that fails part-way leaves nothing behind for the next user of the connection either.
        await Assert.ThrowsAsync<PostgresException>(() =>
            Sql.ScalarAsync<int>(single, "select 1 / 0", Sql.SiteScope(Seed.Site1)));
        Assert.Equal(pidForSite1, await Sql.ScalarAsync<int>(single, "select pg_backend_pid()"));
        Assert.Equal(0L, await Sql.CountAsync(single, site1Device, Sql.SiteScope(Seed.Site2)));
        Assert.Equal(0L, await Sql.CountAsync(single, site1Device));
    }

    [Fact]
    public async Task App_role_cannot_change_the_site_list()
    {
        var update = await Assert.ThrowsAsync<PostgresException>(() =>
            Sql.ScalarAsync<int>(postgres.AppConnectionString, "update trial.site set name = name returning 1", Sql.SiteScope(Seed.Site1)));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, update.SqlState);
        Assert.Equal((long)Seed.Sites, await Sql.CountAsync(postgres.AppConnectionString, "trial.site"));
    }

    private static (string, string)[] Settings(string scope, string siteId) =>
        [.. new[] { ("app.scope", scope), ("app.site_id", siteId) }.Where(setting => setting.Item2.Length > 0)];

    /// <summary>Inserts one device in a transaction that is rolled back.</summary>
    private static Task<int> InsertDeviceAsync(string connectionString, Guid siteId, params (string, string)[] settings) =>
        Sql.ScalarAsync<int>(connectionString, $"""
            insert into identity.device (id, site_id, kind, label, enrolled_at)
            values ('{Guid.CreateVersion7()}', '{siteId}', 'tablet', 'test tablet', now())
            returning 1
            """, settings);
}
