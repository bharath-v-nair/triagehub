using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>Step 1.10: generated data loads into the real schema as the system role, flagged synthetic (review S16), and replay
/// writes the outbox events the live screens listen to.</summary>
public class SyntheticDataTests(PostgresFixture postgres)
{
    private static readonly (string, string) System = ("app.scope", "system");

    /// <summary>A fixed clock: the generator's output depends on the IST hour (shifts, arrival rates), so no test reads the
    /// wall clock. Database checks compare against this time, never <c>now()</c>.</summary>
    private static DateTimeOffset At(int istHour) => new(2026, 11, 10, istHour, 30, 0, TimeSpan.FromHours(5.5));

    [Fact]
    public async Task Loaded_rows_are_all_synthetic_with_unique_tokens_and_reloading_adds_nothing()
    {
        var database = await postgres.CreateDatabaseAsync("synthetic", migrateAndSeed: true);
        var now = At(10);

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
    public async Task The_demo_load_shows_every_seeded_device_reporting_and_plants_one_stuck_tablet_for_the_N33_alert()
    {
        var database = await postgres.CreateDatabaseAsync("syntheticops", migrateAndSeed: true);
        var now = new DateTimeOffset(2026, 11, 10, 9, 30, 0, TimeSpan.FromHours(5.5));

        await Outputs.LoadAsync(Parameters.Load(), "demo", 3, now, database.System, poolSize: 2);

        Assert.Equal(0L, await Sql.CountAsync(database.System, "identity.device where last_seen_at is null", System));
        Assert.Equal(1L, await Sql.CountAsync(database.System, "identity.device where sync_backlog > 0", System));
        Assert.Equal(1L, await Sql.CountAsync(database.System,
            $"identity.device where id = '{SqlWriter.StuckDevice}' and sync_backlog = 2 and sync_oldest_at = '{now.AddMinutes(-16):O}' and last_seen_at = '{now.AddMinutes(-14):O}'", System));
    }

    [Fact]
    public async Task Replay_writes_each_event_with_its_outbox_changes()
    {
        var database = await postgres.CreateDatabaseAsync("replay", migrateAndSeed: true);
        var start = At(10).AddMinutes(-30);
        var events = Replay.Plan(Parameters.Load(), site: 2, seed: 5, start, speed: 10, minutes: 20);

        await Replay.RunAsync(events, database.System, TimeProvider.System, TestContext.Current.CancellationToken);

        var registered = events.Count(e => e.Kind == "register");
        Assert.True(registered > 0);
        Assert.Equal((long)registered, await Sql.CountAsync(database.System, "registration.arrival", System));
        Assert.Equal((long)registered, await Sql.CountAsync(database.System, "platform.outbox where type = 'ArrivalRegistered'", System));
        Assert.Equal((long)events.Count(e => e.Kind is "triage" or "retriage"), await Sql.CountAsync(database.System, "triage.triage", System));
        Assert.Equal((long)events.Count, await Sql.CountAsync(database.System, "platform.outbox where type = 'DisplayTokenChanged'", System));
        Assert.Equal(0L, await Sql.CountAsync(database.System, "platform.outbox where payload->>'token' is null and type = 'DisplayTokenChanged'", System));
    }

    [Fact]
    public async Task The_live_feed_backfills_and_a_restart_writes_nothing_twice_and_closes_what_was_open()
    {
        var database = await postgres.CreateDatabaseAsync("livefeed", migrateAndSeed: true);
        var now = At(10);
        var pool = new VitalsPool(Outputs.DefaultSeed, entriesPerCategory: 2);
        var cancel = TestContext.Current.CancellationToken;
        await using var connection = new Npgsql.NpgsqlConnection(database.System);
        await connection.OpenAsync(cancel);

        // First start: 12 hours of backfill, all sites.
        var feed = new LiveFeed(Parameters.Load(), pool, Outputs.DefaultSeed, now - LiveFeed.Backfill);
        await LiveFeed.WriteAsync(connection, feed.TakeDue(now), cancel);
        var first = await CountsAsync(database.System);
        var open = await Sql.CountAsync(database.System, "triage.arrival_state where status <> 'closed'", System);

        // The container slept for two hours and starts again: the same patients, their stays played on.
        var later = now.AddHours(2);
        var restarted = new LiveFeed(Parameters.Load(), pool, Outputs.DefaultSeed, later - LiveFeed.Backfill);
        await LiveFeed.WriteAsync(connection, restarted.TakeDue(later), cancel);
        var second = await CountsAsync(database.System);

        Assert.True(first.Arrivals > 100, $"only {first.Arrivals} arrivals");
        Assert.Equal(7L, await Sql.ScalarAsync<long>(database.System, "select count(distinct site_id) from registration.arrival", System));
        Assert.Equal(0L, await Sql.CountAsync(database.System, "registration.arrival where not is_synthetic", System));
        Assert.Equal(second.Arrivals, await Sql.ScalarAsync<long>(database.System,
            "select count(distinct (site_id, token_day, token)) from registration.arrival", System));
        Assert.Equal(second.Arrivals, second.Registered);
        Assert.True(second.Arrivals > first.Arrivals);
        Assert.True(second.Dispositions > first.Dispositions);
        // A closed stay never reopens: every disposition's arrival shows as closed.
        Assert.Equal(second.Dispositions, await Sql.CountAsync(database.System, "triage.arrival_state where status = 'closed'", System));
        Assert.True(open > 0);
        Assert.Equal(0L, await Sql.CountAsync(database.System, $"registration.arrival where arrived_at > '{later:O}'", System));
    }

    [Fact]
    public async Task Visits_left_open_by_a_long_sleep_are_closed()
    {
        var database = await postgres.CreateDatabaseAsync("livefeedsleep", migrateAndSeed: true);
        var slept = At(10);
        var pool = new VitalsPool(Outputs.DefaultSeed, entriesPerCategory: 2);
        var cancel = TestContext.Current.CancellationToken;
        await using var connection = new Npgsql.NpgsqlConnection(database.System);
        await connection.OpenAsync(cancel);
        var feed = new LiveFeed(Parameters.Load(), pool, Outputs.DefaultSeed, slept - LiveFeed.Backfill);
        await LiveFeed.WriteAsync(connection, feed.TakeDue(slept), cancel);

        // Asleep for eight days: further back than a restart goes, so the feed alone ends none of these stays.
        var woke = slept.AddDays(8);
        var restarted = new LiveFeed(Parameters.Load(), pool, Outputs.DefaultSeed, LiveFeed.BackfillFrom(woke, slept));
        await LiveFeed.WriteAsync(connection, restarted.TakeDue(woke), cancel);
        const string Open = "registration.arrival a left join triage.arrival_state s on s.arrival_id = a.id where coalesce(s.status, '') <> 'closed'";
        var old = $"{Open} and a.arrived_at < '{woke.AddHours(-24):O}'";
        var stuck = await Sql.CountAsync(database.System, old, System);
        var today = await Sql.CountAsync(database.System, $"{Open} and a.arrived_at >= '{woke.AddHours(-24):O}'", System);
        Assert.True(stuck > 20, $"only {stuck} stuck visits");
        Assert.True(await Sql.CountAsync(database.System, $"{old} and s.arrival_id is null", System) > 0, "no stuck visit without a triage");

        // The feed's own closes can hold planted late entries: only the visits closed here are checked below.
        var closedHere = $"s.arrival_id = any('{{{await Sql.ScalarAsync<string>(database.System, $"select string_agg(a.id::text, ',') from {old}", System)}}}'::uuid[])";
        // Flagged brought dead by mistake, then triaged: alive, so never closed as a death. The same patient has an open zone conflict.
        var mistaken = await Sql.ScalarAsync<Guid>(database.System, $"select a.id from {old} and s.latest_triage_id is not null and not a.brought_dead_flag limit 1", System);
        await Sql.ExecuteAsync(database.System, $"""
            select set_config('app.scope', 'system', false);
            update registration.arrival set brought_dead_flag = true where id = '{mistaken}';
            insert into platform.sync_conflict (id, site_id, arrival_id, kind, first_ref, second_ref, payload, status, created_at)
            select gen_random_uuid(), site_id, id, 'zone_conflict', id, id, jsonb_build_object(), 'open', arrived_at from registration.arrival where id = '{mistaken}';
            """);

        Assert.Equal((int)stuck, await LiveFeed.CloseOldVisitsAsync(connection, woke, cancel));

        Assert.Equal(1L, await Sql.CountAsync(database.System, $"triage.disposition where arrival_id = '{mistaken}' and kind <> 'brought_dead' and validation_flags = '{{demo_auto_closed}}'", System));
        Assert.Equal(1L, await Sql.CountAsync(database.System, $"platform.sync_conflict where arrival_id = '{mistaken}' and status = 'resolved' and outcome = 'visit_ended'", System));

        Assert.Equal(0L, await Sql.CountAsync(database.System, old, System));
        Assert.Equal(today, await Sql.CountAsync(database.System, Open, System));
        // Each closed visit has a decision and an exit, after its last triage and never in the future.
        Assert.Equal(0L, await Sql.CountAsync(database.System, $"""
            triage.arrival_state s left join triage.disposition d on d.arrival_id = s.arrival_id left join triage.ed_exit e on e.arrival_id = s.arrival_id
             where {closedHere} and (d.at is null or e.at is null or e.at < d.at or e.at > '{woke:O}' or s.next_retriage_due_at is not null
               or exists (select 1 from triage.triage t where t.arrival_id = s.arrival_id and t.performed_at > d.at))
            """, System));
        // Black only with a doctor's death decision, as in the app.
        Assert.Equal(0L, await Sql.CountAsync(database.System,
            "triage.arrival_state s join triage.disposition d on d.arrival_id = s.arrival_id where (d.kind in ('brought_dead', 'died_in_ed')) <> (s.current_zone is not distinct from 'black')", System));
        // The boards and the waiting-room screens hear of each one.
        Assert.Equal(0L, await Sql.CountAsync(database.System, $"""
            triage.arrival_state s where {closedHere} and
              (not exists (select 1 from platform.outbox o where o.entity_id = s.arrival_id::text and o.type = 'DispositionRecorded')
               or not exists (select 1 from platform.outbox o where o.entity_id = s.arrival_id::text and o.type = 'DisplayTokenChanged' and o.payload->>'state' = 'removed'))
            """, System));

        // A second run finds nothing to do.
        Assert.Equal(0, await LiveFeed.CloseOldVisitsAsync(connection, woke, cancel));
    }

    // Every hour around each shift change (08, 14, 20 IST) and the end of each doctor's sign-in (Doctors.Handover later).
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(23)]
    public async Task The_live_feed_names_an_on_shift_doctor_for_each_patient_seen_and_keeps_the_latest_re_triage(int istHour)
    {
        var database = await postgres.CreateDatabaseAsync("livefeed_doctors", migrateAndSeed: true);
        var now = At(istHour);
        var cancel = TestContext.Current.CancellationToken;
        await using var connection = new Npgsql.NpgsqlConnection(database.System);
        await connection.OpenAsync(cancel);
        foreach (var sql in new[] { Doctors.StaffSql(), Doctors.SessionsSql(now), Doctors.StaffSql(), Doctors.SessionsSql(now) })
        {
            await using var command = new Npgsql.NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancel);
        }

        var feed = new LiveFeed(Parameters.Load(), new VitalsPool(Outputs.DefaultSeed, entriesPerCategory: 2), Outputs.DefaultSeed, now - LiveFeed.Backfill);
        await LiveFeed.WriteAsync(connection, feed.TakeDue(now), cancel);

        // Running the doctors' SQL twice added nothing; nine doctors per site, none able to sign in.
        Assert.Equal(63L, await Sql.CountAsync(database.System, "identity.staff where user_name like 'syn.doctor.%' and password_hash is null", System));
        // "With" names the doctor only while on shift (GET /staff/doctors-on-shift): every open patient seen has one.
        var seen = await Sql.CountAsync(database.System, "triage.arrival_state where status = 'in_treatment'", System);
        Assert.True(seen > 0);
        Assert.Equal(seen, await WithOnShiftDoctorAsync(database.System, now));
        // Re-triages are written, and the state points at the newest one.
        Assert.True(await Sql.CountAsync(database.System, "triage.triage where seq > 1", System) > 0);
        Assert.Equal(0L, await Sql.CountAsync(database.System, $"""
            triage.arrival_state a join triage.triage t on t.id = a.latest_triage_id
             where exists (select 1 from triage.triage n where n.arrival_id = a.arrival_id and n.seq > t.seq and n.performed_at <= '{now:O}')
            """, System));
    }

    /// <summary>Patients in treatment whose responsible doctor is on shift at <paramref name="now"/> (GET /staff/doctors-on-shift).</summary>
    private static Task<long> WithOnShiftDoctorAsync(string connection, DateTimeOffset now) => Sql.CountAsync(connection, $"""
            triage.arrival_state a where a.status = 'in_treatment' and exists (
              select 1 from identity.device_session s join identity.staff_role r on r.staff_id = s.staff_id and r.site_id = s.site_id and r.role = 'Doctor'
               where s.staff_id = a.responsible_doctor_id and s.site_id = a.site_id and s.shift_started_at <= '{now:O}' and s.expires_at > '{now:O}'
                 and (s.ended_at is null or s.ended_at > '{now:O}'))
            """, System);

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(18)]
    public async Task The_demo_load_names_an_on_shift_doctor_for_each_patient_in_treatment(int istHour)
    {
        var database = await postgres.CreateDatabaseAsync("demo_doctors", migrateAndSeed: true);
        var now = At(istHour);

        await Outputs.LoadAsync(Parameters.Load(), "demo", 3, now, database.System, poolSize: 2);

        var seen = await Sql.CountAsync(database.System, "triage.arrival_state where status = 'in_treatment'", System);
        Assert.True(seen > 0);
        Assert.Equal(seen, await WithOnShiftDoctorAsync(database.System, now));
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
