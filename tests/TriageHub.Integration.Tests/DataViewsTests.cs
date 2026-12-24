using Npgsql;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Ai.Tests.Data;
using TriageHub.Modules.Ai.Data;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>Simulated pilot B (ADR 0030) loaded once into its own database; the data assistant's tests read it.</summary>
public sealed class PilotBDatabase(PostgresFixture postgres) : IAsyncLifetime
{
    public static readonly Guid Site = Ids.Site(PilotB.Site);

    public static readonly Parameters Parameters = Parameters.Load();

    public TestDatabase Database { get; private set; } = null!;

    public IReadOnlyList<PilotWeek> Weeks { get; private set; } = [];

    public async ValueTask InitializeAsync()
    {
        Database = await postgres.CreateDatabaseAsync("pilotb", migrateAndSeed: true);
        Weeks = await PilotBOutput.LoadAsync(Parameters, Outputs.DefaultSeed, Database.System);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// The data assistant's database side (ADR 0032): the de-identified <c>analytics</c> views, the read-only analyst role
/// and the runner. The weekly report is fixed SQL over the views; it must give the generator's own numbers.
/// </summary>
public class DataViewsTests(PilotBDatabase pilot) : IClassFixture<PilotBDatabase>
{

    [Fact]
    public async Task The_weekly_report_over_the_views_equals_the_generator_for_every_pilot_week()
    {
        await using var source = NpgsqlDataSource.Create(pilot.Database.Analyst);
        var runner = new DataQueryRunner(source);
        foreach (var expected in pilot.Weeks)
        {
            var report = await PilotReport.RunAsync(runner, PilotBDatabase.Site, expected.FromWeek, expected.ToWeek, TestContext.Current.CancellationToken);
            var week = $"wk {expected.FromWeek}-{expected.ToWeek}";
            Assert.Equal(expected.Arrivals, report.Arrivals);
            Same(expected.Coverage, report.Coverage, week + " coverage");
            Same(expected.NightCoverage, report.NightCoverage, week + " night coverage");
            Same(expected.Completeness, report.Completeness, week + " completeness");
            Same(expected.MedianTriageMinutes, report.MedianTriageMinutes, week + " median triage minutes", 0.01);
            Same(expected.DuplicateShare, report.DuplicateShare, week + " duplicates");
            // A count of 1-4 is hidden (small-number suppression); 0 and 5+ are shown.
            Assert.Equal(expected.RangeWarnings is > 0 and < SmallCells.Threshold ? null : expected.RangeWarnings, report.RangeWarnings);
            Assert.Equal(expected.Outages, report.Outages);
        }

        // Chapter 1's week 12, as the story tells it.
        var twelve = await PilotReport.RunAsync(runner, PilotBDatabase.Site, 12, 12, TestContext.Current.CancellationToken);
        Assert.InRange((double)twelve.Coverage!, 0.83, 0.85);
        Assert.InRange((double)twelve.NightCoverage!, 0.60, 0.62);
        Assert.InRange((double)twelve.Completeness!, 0.955, 0.975);
        Assert.InRange(twelve.MedianTriageMinutes!.Value, 4.5, 4.7);
        Assert.InRange((double)twelve.DuplicateShare!, 0.025, 0.031);
        Assert.InRange(twelve.RangeWarnings!.Value, 127, 155);
        Assert.Equal(1, twelve.Outages);
    }

    [Fact]
    public async Task The_analyst_role_reads_the_views_of_its_own_site_only_and_no_identifying_column()
    {
        var analyst = pilot.Database.Analyst;
        Assert.True(await Sql.CountAsync(analyst, "analytics.visit", Sql.SiteScope(PilotBDatabase.Site)) > 30_000);
        Assert.Equal(0L, await Sql.CountAsync(analyst, "analytics.visit", Sql.SiteScope(Seed.Site2)));
        Assert.Equal(0L, await Sql.CountAsync(analyst, "analytics.visit")); // no scope: no rows (fail closed)
        Assert.Equal(0L, await Sql.CountAsync(analyst, "analytics.visit", ("app.scope", "all")));
        Assert.True(await Sql.CountAsync(analyst, "analytics.incident", Sql.SiteScope(PilotBDatabase.Site)) > 0);

        foreach (var sql in new[]
        {
            "select count(name) from registration.patient",
            "select count(phone) from registration.patient",
            "select count(uhid) from registration.patient",
            "select count(guardian_name) from registration.arrival",
            "select count(remark) from triage.triage",
            "select count(inputs) from triage.triage",
            "select count(address) from registration.patient",
            "select count(staff_id) from ai.protocol_question",
            "select count(*) from identity.staff",
        })
        {
            var denied = await Assert.ThrowsAsync<PostgresException>(() => Sql.ScalarAsync<long>(analyst, sql, Sql.SiteScope(PilotBDatabase.Site)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }

        // Read only by default; even in a read-write transaction it has no write grant.
        Assert.Equal("on", await Sql.ScalarAsync<string>(analyst, "show default_transaction_read_only"));
        var write = await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(analyst,
            "begin read write; insert into analytics.pilot (site_id, starts_on, ends_on) values (gen_random_uuid(), current_date, current_date); commit"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, write.SqlState);
    }

    /// <summary>The guard blocks each attack first (GuardBypassTests); this is what still holds if it ever misses one.</summary>
    [Fact]
    public async Task An_attack_that_passes_the_guard_is_stopped_by_the_database_too()
    {
        const string readOnly = PostgresErrorCodes.ReadOnlySqlTransaction;
        var attacks = OwaspAttacks.All.Where(a => a.Database is not null).ToList();
        var found = new List<(string, string?)>();
        foreach (var attack in attacks)
        {
            found.Add((attack.Name, await StateAsync(attack.Sql)));
        }

        Assert.Equal(attacks.Select(a => (a.Name, a.Database)), found);

        // The writes were stopped by the read-only transaction; without it the missing grant stops them.
        foreach (var attack in attacks.Where(a => a.Database == readOnly))
        {
            Assert.Equal((attack.Name, PostgresErrorCodes.InsufficientPrivilege), (attack.Name, await StateAsync(attack.Sql, "set transaction read write")));
        }

        async Task<string?> StateAsync(string sql, string? before = null)
        {
            var ct = TestContext.Current.CancellationToken;
            await using var connection = new NpgsqlConnection(pilot.Database.Analyst);
            await connection.OpenAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using var first = new NpgsqlCommand(before ?? "select 1", connection, transaction);
            await first.ExecuteNonQueryAsync(ct);
            if (before is null)
            {
                await DataQueryRunner.PrepareAsync(connection, transaction, PilotBDatabase.Site, ct);
            }

            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return (await Record.ExceptionAsync(() => command.ExecuteNonQueryAsync(ct)) as PostgresException)?.SqlState;
        }
    }

    [Fact]
    public async Task A_view_named_without_its_schema_runs_too()
    {
        await using var source = NpgsqlDataSource.Create(pilot.Database.Analyst);
        var result = await new DataQueryRunner(source).RunAsync(SqlGuard.Check("select count(*) as patients from visit"), PilotBDatabase.Site, TestContext.Current.CancellationToken);
        Assert.Single(result.Rows);
    }

    [Fact]
    public async Task The_runner_caps_the_rows_and_hides_small_groups()
    {
        await using var source = NpgsqlDataSource.Create(pilot.Database.Analyst);
        var runner = new DataQueryRunner(source);
        var site = PilotBDatabase.Site;
        var ct = TestContext.Current.CancellationToken;

        var many = await runner.RunAsync(SqlGuard.Check("select day, arrival_hour, count(*) as patients from analytics.visit group by day, arrival_hour"), site, ct);
        Assert.True(many.More);
        Assert.Equal(DataQueryRunner.MaxRows, many.Rows.Count + many.HiddenRows); // the first 200, less the small groups

        // Week 13's Red patients by hour: some hours hold fewer than 5, and those rows are left out whole.
        var small = await runner.RunAsync(SqlGuard.Check(
            "select arrival_hour, count(*) as patients from analytics.visit where pilot_week = 13 and zone = 'red' group by arrival_hour"), site, ct);
        Assert.False(small.More);
        Assert.True(small.HiddenRows > 0, "no small group in week 13's Red patients by hour");
        Assert.All(small.Rows, r => Assert.True((long)r[1]! >= SmallCells.Threshold));
        Assert.Equal(["arrival_hour", "patients"], small.Columns);

        // Another site's scope sees nothing of pilot B.
        var other = await runner.RunAsync(SqlGuard.Check("select count(*) as patients from analytics.visit"), Seed.Site2, ct);
        Assert.Equal(1, other.HiddenRows);
        Assert.Empty(other.Rows);

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(SqlGuard.Check("drop table analytics.pilot"), site, ct));
    }

    [Fact]
    public async Task The_runner_works_in_a_read_only_transaction_with_a_time_limit()
    {
        await using var connection = new NpgsqlConnection(pilot.Database.Analyst);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await DataQueryRunner.PrepareAsync(connection, transaction, PilotBDatabase.Site, TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "select current_setting('transaction_read_only') || ' ' || current_setting('statement_timeout')", connection, transaction);
        Assert.Equal("on 5s", await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    private static void Same(double? expected, decimal? actual, string what, double tolerance = 0.0001) =>
        Assert.True(expected is null ? actual is null : actual is { } a && Math.Abs((double)a - expected.Value) <= tolerance,
            $"{what}: generator {expected}, report {actual}");

    private static void Same(double? expected, double? actual, string what, double tolerance) =>
        Assert.True(expected is null ? actual is null : actual is { } a && Math.Abs(a - expected.Value) <= tolerance,
            $"{what}: generator {expected}, report {actual}");
}
