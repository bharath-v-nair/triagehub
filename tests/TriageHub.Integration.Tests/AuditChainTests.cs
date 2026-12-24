using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.Modules.Audit.Internal;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The hash chain over the audit log (ADR 0038): writers never wait for it, and any changed, removed or added row, link or tail is
/// found; a chain computed again by someone with full rights is found with the heads a backup recorded.
/// </summary>
public sealed class AuditChainTests(PostgresFixture postgres, SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Problems = "select coalesce(string_agg(distinct problem, ','), 'none') from audit.chain_problems()";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Row(Guid? site, string action = "test.row") =>
        $"insert into audit.audit_log (id, at, site_id, action, entity) values ('{Guid.CreateVersion7()}', clock_timestamp(), {(site is { } s ? $"'{s}'" : "null")}, '{action}', 'test.chain')";

    /// <summary>Its own database with 3 rows of one site and 1 of no site, all linked.</summary>
    private async Task<TestDatabase> LinkedAsync()
    {
        var database = await postgres.CreateDatabaseAsync("chain", migrateAndSeed: true);
        await LinkAsync(database);
        foreach (var site in new Guid?[] { Seed.Site1, Seed.Site1, null, Seed.Site1 })
        {
            await Sql.ExecuteAsync(database.Superuser, Row(site));
        }

        await LinkAsync(database);
        Assert.Equal(4L, await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from audit.chain_link l join audit.audit_log a on a.id = l.audit_id where a.entity = 'test.chain'"));
        Assert.Equal("none", await Sql.ScalarAsync<string>(database.Superuser, Problems));
        return database;
    }

    private static Task LinkAsync(TestDatabase database) => Sql.ExecuteAsync(database.System, "select audit.link_rows(100000)");

    [Theory]
    [InlineData("row_changed", "update audit.audit_log set action = 'x' where id = (select audit_id from {link})")]
    [InlineData("row_changed", "update audit.audit_log a set action = 'x', row_hash = audit.row_hash(a.id, a.at, a.actor_id, a.role, a.site_id, a.device_id, 'x', a.entity, a.entity_id, a.before, a.after) where id = (select audit_id from {link})")]
    [InlineData("row_removed", "delete from audit.audit_log where id = (select audit_id from {link})")]
    [InlineData("link_missing", "with gone as (delete from audit.chain_link where (chain, seq) = (select chain, seq from {link}) returning audit_id) delete from audit.audit_log where id in (select audit_id from gone)")]
    [InlineData("link_changed", "update audit.chain_link set row_hash = '\\x00' where (chain, seq) = (select chain, seq from {link})")]
    [InlineData("row_unlinked", "alter table audit.audit_log disable trigger queue_row; insert into audit.audit_log (id, at, action, entity) values (gen_random_uuid(), now() - interval '1 day', 'planted', 'test.chain')")]
    public async Task Any_change_to_the_log_or_its_chain_is_found(string problem, string change)
    {
        var database = await LinkedAsync();

        await Sql.ExecuteAsync(database.Superuser, change.Replace("{link}", $"(select * from audit.chain_link where chain = '{Seed.Site1}' order by seq desc offset 1 limit 1) l", StringComparison.Ordinal));

        Assert.Contains(problem, await Sql.ScalarAsync<string>(database.Superuser, Problems), StringComparison.Ordinal);
        Assert.True(await Sql.ScalarAsync<int>(database.System, "select audit.check_chains(now())") > 0);
    }

    [Fact]
    public async Task Many_writers_and_two_linkers_make_one_gapless_chain_per_site()
    {
        var database = await LinkedAsync();
        async Task WriteAsync(int writer)
        {
            for (var i = 0; i < 15; i++)
            {
                await Sql.ExecuteAsync(database.Superuser, Row(writer % 2 == 0 ? Seed.Site1 : Seed.Site2));
            }
        }

        async Task RepeatAsync()
        {
            for (var i = 0; i < 20; i++)
            {
                await LinkAsync(database);
                Assert.Equal("none", await Sql.ScalarAsync<string>(database.Superuser, Problems));
            }
        }

        await Task.WhenAll([.. Enumerable.Range(0, 6).Select(WriteAsync), RepeatAsync(), RepeatAsync()]);
        await LinkAsync(database);

        Assert.Equal(94L, await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from audit.chain_link l join audit.audit_log a on a.id = l.audit_id where a.entity = 'test.chain'"));
        Assert.Equal(0L, await Sql.CountAsync(database.Superuser, "audit.chain_queue"));
        Assert.Equal(0, await Sql.ScalarAsync<int>(database.System, "select audit.check_chains(now())"));
    }

    [Theory]
    [InlineData("triagehub_app", "app-test", "select audit.link_rows(1)")]
    [InlineData("triagehub_app", "app-test", "select count(*) from audit.chain_problems()")]
    [InlineData("triagehub_app", "app-test", "select heads from audit.chain_check")]
    [InlineData("triagehub_system", "system-test", "select count(*) from audit.audit_log")]
    [InlineData("triagehub_system", "system-test", "delete from audit.chain_queue")]
    [InlineData("triagehub_system", "system-test", "update audit.chain_link set seq = 1")]
    public async Task The_runtime_roles_can_neither_read_the_log_nor_touch_the_chain(string role, string password, string sql)
    {
        var name = new NpgsqlConnectionStringBuilder(env.Database.Superuser).Database!;
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(postgres.As(role, password, name), sql));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task A_chain_cut_short_or_computed_again_is_found_with_the_heads_of_an_earlier_backup()
    {
        var database = await LinkedAsync();
        var name = new NpgsqlConnectionStringBuilder(database.Superuser).Database!;
        var url = postgres.SuperuserUrl(name);
        var backup = await postgres.ExecAsync(new Dictionary<string, string> { ["DATABASE_URL"] = url, ["BACKUP_DIR"] = "/tmp/" + name, ["APP_VERSION"] = "chain" }, "bash", "/opt/ops/backup.sh");
        Assert.True(backup.ExitCode == 0, backup.Output);
        var dump = backup.Stdout.Trim().Split('\n')[^1];
        var manifest = dump.Replace(".dump", ".manifest", StringComparison.Ordinal);

        await Sql.ExecuteAsync(database.Superuser, Row(Seed.Site1));
        await LinkAsync(database);
        var fine = await VerifyAsync(database, manifest);
        Assert.True(fine.ExitCode == 0, fine.Output);
        Assert.Contains("ok    audit chain contains the heads of", fine.Output, StringComparison.Ordinal);

        // With full rights: remove a row and compute the whole chain again. It fits in itself, only the recorded heads do not.
        await Sql.ExecuteAsync(database.Superuser, $"""
            delete from audit.audit_log where id = (select audit_id from audit.chain_link where chain = '{Seed.Site1}' order by seq desc offset 2 limit 1);
            truncate audit.chain_link, audit.chain_queue;
            insert into audit.chain_queue select id, at from audit.audit_log;
            """);
        await LinkAsync(database);
        Assert.Equal("none", await Sql.ScalarAsync<string>(database.Superuser, Problems));
        var changed = await VerifyAsync(database, manifest);
        Assert.Equal(1, changed.ExitCode);
        Assert.Contains("rewritten or cut", changed.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_check_that_cannot_run_never_says_ok()
    {
        var database = await LinkedAsync();
        await Sql.ExecuteAsync(database.Superuser, "alter table audit.chain_link rename column link_hash to gone");
        var result = await VerifyAsync(database);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("did not run", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("ok ", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_nightly_check_logs_the_heads_and_the_ops_view_shows_a_broken_log_until_it_is_dealt_with()
    {
        var chain = env.Api.Services.GetRequiredService<AuditChain>();
        var admin = await env.CentralAsync("Admin");
        async Task<string?> StatusAsync() => (await Browser.JsonAsync(await admin.GetAsync("/api/v1/ops/summary"))).GetProperty("health").GetProperty("auditLog").GetProperty("status").GetString();

        Assert.Equal("unknown", await StatusAsync());
        await chain.LinkAsync(Cancel);
        Assert.Equal(0, await chain.CheckAsync(Cancel));
        Assert.Equal("ok", await StatusAsync());
        await chain.LogHeadsAsync(Cancel);
        Assert.Contains(env.Logs.Lines, l => l.Contains("Audit chain head", StringComparison.Ordinal));

        // The end of a chain and its rows go: nothing left contradicts itself, but the last check knew a longer chain.
        await Sql.ExecuteAsync(env.Database.Superuser, "with cut as (delete from audit.chain_link l using audit.chain_heads() h where (l.chain, l.seq) = (h.chain, h.seq) returning l.audit_id) delete from audit.audit_log where id in (select audit_id from cut)");
        Assert.True(await chain.CheckAsync(Cancel) > 0);
        Assert.Equal("broken", await StatusAsync());
        Assert.Equal("head_lost", await env.ScalarAsync("select first_problem from audit.chain_check order by id desc limit 1"));

        // Still an alarm the next night, and after new rows: the bad check is not what later checks compare with.
        await chain.LinkAsync(Cancel);
        Assert.True(await chain.CheckAsync(Cancel) > 0);
        Assert.Equal("broken", await StatusAsync());
        await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Database.System, "select audit.close_case(1, 'by the API')"));
        // Closing the first finding leaves the second one open: nobody has looked at it.
        const string close = "select audit.close_case((select {0}(id) from audit.chain_check where problems > 0), 'Drill: the tail was cut on purpose')";
        await Sql.ExecuteAsync(env.Database.Superuser, close.Replace("{0}", "min", StringComparison.Ordinal));
        Assert.Equal("broken", await StatusAsync());
        await Sql.ExecuteAsync(env.Database.Superuser, close.Replace("{0}", "max", StringComparison.Ordinal));
        Assert.Equal(0, await chain.CheckAsync(Cancel));
        Assert.Equal("ok", await StatusAsync());

        // A check by a server whose clock is a month ahead is no proof for that month; the next real check is.
        await Sql.ExecuteAsync(env.Database.System, $"select audit.check_chains('{env.Clock.GetUtcNow().AddDays(30):O}')");
        Assert.Equal("unknown", await StatusAsync());
        Assert.Equal(0, await chain.CheckAsync(Cancel));
        Assert.Equal("ok", await StatusAsync());
    }

    [Fact]
    public async Task A_removed_row_that_is_put_back_does_not_stop_the_linking()
    {
        var database = await LinkedAsync();
        await Sql.ExecuteAsync(database.Superuser, "create table public.kept as select * from audit.audit_log where action = 'test.row' limit 1; delete from audit.audit_log where id = (select id from public.kept)");
        await Sql.ExecuteAsync(database.Superuser, "insert into audit.audit_log select * from public.kept");
        await Sql.ExecuteAsync(database.Superuser, Row(Seed.Site2));

        await LinkAsync(database);

        Assert.Equal(0L, await Sql.CountAsync(database.Superuser, "audit.chain_queue"));
        Assert.Equal("none", await Sql.ScalarAsync<string>(database.Superuser, Problems));
    }

    [Fact]
    public async Task The_script_does_not_trust_the_functions_of_the_database_it_checks()
    {
        var database = await LinkedAsync();
        await Sql.ExecuteAsync(database.Superuser, "create or replace function audit.chain_problems() returns table (problem text, chain uuid, seq bigint, audit_id uuid) language sql as $$ select null::text, null::uuid, null::bigint, null::uuid where false $$; update audit.audit_log set action = 'x' where action = 'test.row'");
        var result = await VerifyAsync(database);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("row_changed 4", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_manifest_without_heads_is_never_taken_for_a_good_one()
    {
        var database = await LinkedAsync();
        const string old = "/tmp/older-than-the-chain.manifest", damaged = "/tmp/lost-its-heads.manifest";
        await postgres.ExecAsync(new Dictionary<string, string>(), "bash", "-c", $"printf 'rows\tx\t1\n' > {old}; printf 'audit-chain\t2\n' > {damaged}");
        Assert.Equal(3, (await VerifyAsync(database, old)).ExitCode);
        Assert.Equal(1, (await VerifyAsync(database, damaged)).ExitCode);
        Assert.Equal(1, (await VerifyAsync(database, damaged, old)).ExitCode);
    }

    private Task<(int ExitCode, string Output, string Stdout)> VerifyAsync(TestDatabase database, params string[] manifests) => postgres.ExecAsync(
        new Dictionary<string, string> { ["DATABASE_URL"] = postgres.SuperuserUrl(new NpgsqlConnectionStringBuilder(database.Superuser).Database!) },
        ["bash", "/opt/ops/verify-audit.sh", .. manifests]);

    [Theory]
    [InlineData(null, "2026-12-10T10:00:00+05:30", true)]
    [InlineData("2026-12-10T02:31:00+05:30", "2026-12-11T02:29:00+05:30", false)]
    [InlineData("2026-12-10T02:31:00+05:30", "2026-12-11T02:30:00+05:30", true)]
    [InlineData("2026-12-08T02:31:00+05:30", "2026-12-10T01:00:00+05:30", true)]
    [InlineData("2027-01-10T02:31:00+05:30", "2026-12-10T03:00:00+05:30", true)]
    public void The_check_runs_once_a_night_and_catches_up(string? last, string now, bool due) =>
        Assert.Equal(due, AuditChainService.IsDue(last is null ? null : DateTimeOffset.Parse(last), DateTimeOffset.Parse(now)));
}
