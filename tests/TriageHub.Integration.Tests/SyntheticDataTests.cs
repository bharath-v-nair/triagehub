using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>Step 1.10: generated data loads into the real schema as the system role, flagged synthetic (review S16), and replay
/// writes the outbox events the live screens listen to.</summary>
public class SyntheticDataTests(PostgresFixture postgres)
{
    private static readonly (string, string) System = ("app.scope", "system");

    [Fact]
    public async Task Loaded_rows_are_all_synthetic_with_unique_tokens_and_reloading_adds_nothing()
    {
        var database = await postgres.CreateDatabaseAsync("synthetic", migrateAndSeed: true);
        var now = DateTimeOffset.UtcNow;

        var loaded = await Outputs.LoadAsync(Parameters.Load(), "snapshot", 3, now, database.System, poolSize: 2);
        var counts = await CountsAsync(database.System);
        await Outputs.LoadAsync(Parameters.Load(), "snapshot", 3, now, database.System, poolSize: 2);

        Assert.True(loaded > 10, $"only {loaded} arrivals");
        Assert.Equal(loaded, counts.Arrivals);
        Assert.Equal(0L, await Sql.CountAsync(database.System, "registration.arrival where not is_synthetic or is_training", System));
        Assert.Equal(counts.Arrivals, await Sql.ScalarAsync<long>(database.System,
            "select count(distinct (site_id, token_day, token)) from registration.arrival", System));
        Assert.True(counts.Triages > 0 && counts.Dispositions > 0, counts.ToString());
        // A live-window profile also feeds the change feed that drives the boards and displays, once per event.
        Assert.Equal(counts.Arrivals, counts.Registered);
        Assert.Equal(counts, await CountsAsync(database.System));
    }

    [Fact]
    public async Task Replay_writes_each_event_with_its_outbox_changes()
    {
        var database = await postgres.CreateDatabaseAsync("replay", migrateAndSeed: true);
        var start = DateTimeOffset.UtcNow.AddMinutes(-30);
        var events = Replay.Plan(Parameters.Load(), site: 2, seed: 5, start, speed: 10, minutes: 20);

        await Replay.RunAsync(events, database.System, TimeProvider.System, TestContext.Current.CancellationToken);

        var registered = events.Count(e => e.Kind == "register");
        Assert.True(registered > 0);
        Assert.Equal((long)registered, await Sql.CountAsync(database.System, "registration.arrival", System));
        Assert.Equal((long)registered, await Sql.CountAsync(database.System, "platform.outbox where type = 'ArrivalRegistered'", System));
        Assert.Equal((long)events.Count(e => e.Kind == "triage"), await Sql.CountAsync(database.System, "triage.triage", System));
        Assert.Equal((long)events.Count, await Sql.CountAsync(database.System, "platform.outbox where type = 'DisplayTokenChanged'", System));
        Assert.Equal(0L, await Sql.CountAsync(database.System, "platform.outbox where payload->>'token' is null and type = 'DisplayTokenChanged'", System));
    }

    private static async Task<(long Arrivals, long Patients, long Triages, long States, long Dispositions, long Registered, long Events)> CountsAsync(string connection) => (
        await Sql.CountAsync(connection, "registration.arrival", System),
        await Sql.CountAsync(connection, "registration.patient", System),
        await Sql.CountAsync(connection, "triage.triage", System),
        await Sql.CountAsync(connection, "triage.arrival_state", System),
        await Sql.CountAsync(connection, "triage.disposition", System),
        await Sql.CountAsync(connection, "platform.outbox where type = 'ArrivalRegistered'", System),
        await Sql.CountAsync(connection, "platform.outbox", System));
}
