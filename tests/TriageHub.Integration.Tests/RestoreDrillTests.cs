using System.Diagnostics;
using Npgsql;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>
/// N17, the restore drill: a database holding a synthetic day is backed up with <c>deploy/ops/backup.sh</c> and restored with
/// <c>deploy/ops/restore.sh</c> into a second, empty database, inside the postgres:18 container (so the dump tools match the
/// server). The drill fails if the restore fails or any count, schema version or RLS setting differs, and it records the time.
/// </summary>
public class RestoreDrillTests(PostgresFixture postgres)
{
    [Fact]
    public async Task A_backup_restores_into_an_empty_database_with_the_same_rows_migrations_and_row_security()
    {
        var source = await postgres.CreateDatabaseAsync("drillsrc", migrateAndSeed: true);
        var target = "drilltgt_" + Guid.NewGuid().ToString("N")[..8];
        await Sql.ExecuteAsync(postgres.SuperuserConnectionString, $"create database {target}");
        var now = new DateTimeOffset(2026, 11, 10, 10, 30, 0, TimeSpan.FromHours(5.5));
        var arrivals = await Outputs.LoadAsync(Parameters.Load(), "snapshot", 3, now, source.System, poolSize: 2);
        Assert.True(arrivals > 10, $"only {arrivals} synthetic arrivals to back up");

        await Sql.ExecuteAsync(source.Superuser, "insert into audit.audit_log (id, at, action, entity) values (gen_random_uuid(), now(), 'drill', 'test.drill')");
        await Sql.ExecuteAsync(source.System, "select audit.link_rows(1000000)");
        var sourceName = new NpgsqlConnectionStringBuilder(source.Superuser).Database!;
        var dir = "/tmp/drill-" + target;
        var backupClock = Stopwatch.StartNew();
        var backup = await postgres.ExecAsync(
            new Dictionary<string, string> { ["DATABASE_URL"] = postgres.SuperuserUrl(sourceName), ["BACKUP_DIR"] = dir, ["APP_VERSION"] = "drill" },
            "bash", "/opt/ops/backup.sh");
        var backupSeconds = backupClock.Elapsed.TotalSeconds;
        Assert.True(backup.ExitCode == 0, backup.Output);
        var dump = backup.Stdout.Trim().Split('\n')[^1];
        Assert.Matches(@"^/tmp/drill-\w+/triagehub-\d{8}T\d{6}Z-drill\.dump$", dump);
        Assert.DoesNotContain("postgresql://", backup.Output);

        var restoreClock = Stopwatch.StartNew();
        var restore = await postgres.ExecAsync(
            new Dictionary<string, string> { ["DATABASE_URL"] = postgres.SuperuserUrl(target) }, "bash", "/opt/ops/restore.sh", dump);
        var restoreSeconds = restoreClock.Elapsed.TotalSeconds;
        Assert.True(restore.ExitCode == 0, restore.Output);
        Assert.Contains("ok    row counts per table", restore.Output);
        Assert.Contains("ok    migration version per module", restore.Output);
        Assert.Contains("ok    row-level security", restore.Output);
        Assert.Contains("ok    audit log matches its chain", restore.Output);
        Assert.Contains("ok    audit chain contains the heads of", restore.Output);

        // The restored copy is a working database: row security still filters the app role, and the system scope sees every row.
        string As(string role, string password) => new NpgsqlConnectionStringBuilder(postgres.As(role, password, target)) { Pooling = false }.ConnectionString;
        Assert.Equal(arrivals, await Sql.CountAsync(As("triagehub_system", "system-test"), "registration.arrival", ("app.scope", "system")));
        Assert.Equal(0L, await Sql.CountAsync(As("triagehub_app", "app-test"), "registration.arrival", Sql.SiteScope(Guid.Empty)));
        Assert.Equal(0L, await Sql.CountAsync(As("triagehub_app", "app-test"), "registration.arrival"));

        // The drill's number, for docs/runbook.md and the CI job summary.
        var line = $"restore drill: {arrivals} synthetic arrivals, backup {backupSeconds:F1} s, restore {restoreSeconds:F1} s (RTO claimed 3600 s)";
        Console.WriteLine(line);
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
        {
            await File.AppendAllTextAsync(summary, $"### {line}{Environment.NewLine}", TestContext.Current.CancellationToken);
        }

        Assert.True(restoreSeconds < 300, line);
    }

    [Fact]
    public async Task Restore_refuses_a_database_that_is_not_empty()
    {
        var source = await postgres.CreateDatabaseAsync("drillfull", migrateAndSeed: true);
        var name = new NpgsqlConnectionStringBuilder(source.Superuser).Database!;
        var dir = "/tmp/drill-" + name;
        var backup = await postgres.ExecAsync(
            new Dictionary<string, string> { ["DATABASE_URL"] = postgres.SuperuserUrl(name), ["BACKUP_DIR"] = dir, ["APP_VERSION"] = "drill" },
            "bash", "/opt/ops/backup.sh");
        Assert.True(backup.ExitCode == 0, backup.Output);

        var restore = await postgres.ExecAsync(
            new Dictionary<string, string> { ["DATABASE_URL"] = postgres.SuperuserUrl(name) }, "bash", "/opt/ops/restore.sh", backup.Stdout.Trim().Split('\n')[^1]);

        Assert.NotEqual(0, restore.ExitCode);
        Assert.Contains("not empty", restore.Output);
    }
}
