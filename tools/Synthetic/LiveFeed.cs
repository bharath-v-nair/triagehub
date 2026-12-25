using System.Text;
using Npgsql;

namespace TriageHub.Synthetic;

/// <summary>
/// The hosted demo's live ED (step 1.14): patients keep arriving at all seven sites at the real hourly pattern, each stay played
/// to its end in real time. Unlike <see cref="Replay"/> (one site, one bounded visitor session) it runs for as long as the hosted
/// container is awake, and stops when it sleeps, so the database can sleep too.
/// <para>
/// Every IST hour is generated from the seed and the hour alone, and every write skips rows already present, so a restart
/// simply starts again <see cref="Backfill"/> before now: the hours the container slept through are filled in, open stays are
/// played on to their end, and nothing is written twice.
/// </para>
/// </summary>
public sealed class LiveFeed(Parameters parameters, VitalsPool pool, ulong seed, DateTimeOffset from)
{
    /// <summary>How far before the last written arrival a (re)start begins: longer than the longest usual stay, so every stay
    /// open when the container slept is played on to its end.</summary>
    public static readonly TimeSpan Backfill = TimeSpan.FromHours(12);

    /// <summary>A visit open for longer than this is closed (<see cref="CloseOldVisitsAsync"/>): almost no generated stay lasts a day.</summary>
    public static readonly TimeSpan LongestVisit = TimeSpan.FromHours(24);

    /// <summary>The furthest back a start goes, however long the container slept (CPU on a 0.1-CPU instance).</summary>
    public static readonly TimeSpan MaxBackfill = TimeSpan.FromHours(48);

    private const int MaxConsecutiveFailures = 5;

    private const int EventsPerTransaction = 400;

    private static readonly TimeSpan DeviceRefresh = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan CloseOldEvery = TimeSpan.FromHours(1);

    private readonly PriorityQueue<ReplayEvent, (DateTimeOffset At, long Order)> _pending = new();
    private DateTimeOffset _nextHour = HourStart(from);

    /// <summary>The start of the first generated hour.</summary>
    public DateTimeOffset From { get; } = HourStart(from);
    private long _order;

    /// <summary>When the next event is due, or the next hour must be generated; whichever is first.</summary>
    public DateTimeOffset NextAt => _pending.TryPeek(out _, out var key) && key.At < _nextHour ? key.At : _nextHour;

    /// <summary>
    /// The events of every arrival in one IST hour at all sites, with each stay played to its end. An arrival's events keep their
    /// order (register, triage, seen, close) even when a late entry carries an earlier clock time, so its state never steps back.
    /// </summary>
    public static IReadOnlyList<ReplayEvent> HourEvents(Parameters parameters, VitalsPool pool, ulong seed, DateTimeOffset hour)
    {
        var generator = new Generator(parameters, pool, seed);
        var profile = new Profile("live", null, 1, 1.0, null, null);
        var events = new List<ReplayEvent>();
        foreach (var arrival in generator.Arrivals(profile, hour.AddHours(1), DateTimeOffset.MaxValue))
        {
            var at = DateTimeOffset.MinValue;
            foreach (var e in Replay.Events(arrival))
            {
                at = e.At > at ? e.At : at;
                events.Add(e with { At = at });
            }
        }

        return events;
    }

    /// <summary>Takes every event due by <paramref name="now"/>, oldest first, generating new hours as they start.</summary>
    public IReadOnlyList<ReplayEvent> TakeDue(DateTimeOffset now)
    {
        while (_nextHour <= now)
        {
            foreach (var e in HourEvents(parameters, pool, seed, _nextHour))
            {
                _pending.Enqueue(e, (e.At, _order++));
            }

            _nextHour = _nextHour.AddHours(1);
        }

        var due = new List<ReplayEvent>();
        while (_pending.TryPeek(out var e, out var key) && key.At <= now)
        {
            due.Add(_pending.Dequeue());
        }

        return due;
    }

    /// <summary>
    /// Runs until cancelled: writes the backfill, then each event at its moment, and keeps the seeded devices reporting so the
    /// ops view (S7) looks alive. A database error (Neon waking, a dropped connection) starts it over after a short pause;
    /// the writes are idempotent, so starting over is safe.
    /// </summary>
    public static async Task RunAsync(Parameters parameters, ulong seed, string connectionString, TimeProvider time, Action<string> log, CancellationToken cancel, bool closeOld = false)
    {
        var pool = new VitalsPool(seed);
        var failures = 0;
        while (!cancel.IsCancellationRequested)
        {
            var started = time.GetUtcNow();
            try
            {
                await RunOnceAsync(parameters, pool, seed, connectionString, time, log, closeOld, cancel);
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested && ex is NpgsqlException or TimeoutException or IOException)
            {
                // A run that lasted a while was a passing outage, not a repeating fault: count from zero again.
                failures = time.GetUtcNow() - started > TimeSpan.FromMinutes(5) ? 1 : failures + 1;
                if (failures >= MaxConsecutiveFailures)
                {
                    // A fault that repeats (a SQL bug) should not loop quietly: stopping stops the container, which shows in Render.
                    throw new InvalidOperationException($"Live feed: {failures} database errors in a row ({ex.GetType().Name}); stopping");
                }

                // The type only: messages can carry SQL with synthetic patient values, and logs never hold identifiers.
                log($"Live feed: database error ({ex.GetType().Name}); starting over in 15 s");
                await Task.Delay(TimeSpan.FromSeconds(15), time, cancel);
            }
        }
    }

    /// <summary>Where a (re)start begins: <see cref="Backfill"/> before the last written arrival, at least that far before now,
    /// at most <see cref="MaxBackfill"/>.</summary>
    public static DateTimeOffset BackfillFrom(DateTimeOffset now, DateTimeOffset? lastArrival)
    {
        var from = (lastArrival ?? now) - Backfill;
        var latest = now - Backfill;
        var earliest = now - MaxBackfill;
        return from > latest ? latest : from < earliest ? earliest : from;
    }

    private static async Task RunOnceAsync(Parameters parameters, VitalsPool pool, ulong seed, string connectionString, TimeProvider time, Action<string> log, bool closeOld, CancellationToken cancel)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancel);
        var start = time.GetUtcNow();
        var feed = new LiveFeed(parameters, pool, seed, BackfillFrom(start, await LastArrivalAsync(connection, cancel)));
        var today = DateOnly.MinValue;
        var devicesAt = DateTimeOffset.MinValue;
        var closedAt = DateTimeOffset.MinValue;
        var backfilled = false;
        await ExecuteAsync(connection, Doctors.StaffSql(), cancel);
        while (!cancel.IsCancellationRequested)
        {
            var now = time.GetUtcNow();
            var istToday = DateOnly.FromDateTime(now.ToOffset(Generator.Ist).DateTime);
            if (istToday != today)
            {
                // The stepped-wedge schedule and the rollups of every closed day (S8), once a day; present rows are skipped.
                await ExecuteAsync(connection, History.Sql(History.Schedule(parameters), History.Days(parameters, seed, istToday)), cancel);
                today = istToday;
            }

            var due = feed.TakeDue(now);
            await WriteAsync(connection, due, cancel);

            if (!backfilled)
            {
                log($"Live feed: backfilled {due.Count} events since {(start - feed.From).TotalHours:0.#} h ago; now live at all sites");
                backfilled = true;
            }

            // After the backfill, so a stay that the feed can still play on ends at its own time.
            if (closeOld && now - closedAt >= CloseOldEvery)
            {
                try
                {
                    if (await CloseOldVisitsAsync(connection, now, cancel) is > 0 and var closed)
                    {
                        log($"Live feed: closed {closed} visits open for more than a day");
                    }
                }
                catch (NpgsqlException e) when (connection.State == System.Data.ConnectionState.Open)
                {
                    // Tidying must not stop the demo: old patients are better than no demo. It is tried again in an hour.
                    log($"Live feed: could not close old visits: {e.GetType().Name} {e.SqlState}");
                }

                closedAt = now;
            }

            if (now - devicesAt >= DeviceRefresh)
            {
                await ExecuteAsync(connection, SqlWriter.DeviceState(now), cancel);
                await ExecuteAsync(connection, Doctors.SessionsSql(now), cancel);
                devicesAt = now;
            }

            var wait = Min(feed.NextAt, devicesAt + DeviceRefresh) - time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait < TimeSpan.FromMinutes(1) ? wait : TimeSpan.FromMinutes(1), time, cancel);
            }
        }
    }

    /// <summary>
    /// Ends every visit open for longer than <see cref="LongestVisit"/>, half an hour after its last triage, with the rows and
    /// board events of a normal close. For the hosted demo only (<c>--close-old true</c>): when its server sleeps for longer than
    /// <see cref="MaxBackfill"/>, nobody plays the open stays on, and nobody closes a visitor's own patient. Never for real data:
    /// there a person checks who has left (ADR 0024).
    /// </summary>
    /// <returns>How many visits were closed.</returns>
    public static async Task<int> CloseOldVisitsAsync(NpgsqlConnection connection, DateTimeOffset now, CancellationToken cancel)
    {
        await using var tx = await connection.BeginTransactionAsync(cancel);
        await using (var scope = new NpgsqlCommand("select set_config('app.scope', 'system', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(cancel);
        }

        var old = new List<Guid>();
        await using (var pick = new NpgsqlCommand(SqlWriter.LockOldVisits, connection, tx))
        {
            pick.Parameters.AddWithValue((now - LongestVisit).ToUniversalTime());
            await using var reader = await pick.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                old.Add(reader.GetGuid(0));
            }
        }

        // A second statement, so it sees what a visitor saved just before the lock.
        await using var close = new NpgsqlCommand(SqlWriter.CloseOldVisits, connection, tx) { CommandTimeout = 120 };
        close.Parameters.AddWithValue(now.ToUniversalTime());
        close.Parameters.AddWithValue(old.ToArray());
        var closed = Convert.ToInt32(await close.ExecuteScalarAsync(cancel), System.Globalization.CultureInfo.InvariantCulture);
        await tx.CommitAsync(cancel);
        return closed;
    }

    private static async Task<DateTimeOffset?> LastArrivalAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var tx = await connection.BeginTransactionAsync(cancel);
        await using var scope = new NpgsqlCommand("select set_config('app.scope', 'system', true)", connection, tx);
        await scope.ExecuteNonQueryAsync(cancel);
        await using var last = new NpgsqlCommand("select max(arrived_at) from registration.arrival where is_synthetic", connection, tx);
        var value = await last.ExecuteScalarAsync(cancel);
        await tx.CommitAsync(cancel);
        return value is DateTime utc ? new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : null;
    }

    /// <summary>Writes events in order, a few hundred per transaction, with their outbox rows; rows already present are skipped.</summary>
    public static async Task WriteAsync(NpgsqlConnection connection, IReadOnlyList<ReplayEvent> events, CancellationToken cancel)
    {
        foreach (var batch in events.Chunk(EventsPerTransaction))
        {
            var sql = new StringBuilder(SqlWriter.Begin);
            foreach (var e in batch)
            {
                SqlWriter.Event(sql, e);
            }

            await ExecuteAsync(connection, sql.Append(SqlWriter.Commit).ToString(), cancel);
        }
    }

    /// <summary>The start of the IST hour holding <paramref name="t"/> (IST is UTC+5:30, so its hours start at :30 UTC).</summary>
    private static DateTimeOffset HourStart(DateTimeOffset t)
    {
        var ist = t.ToOffset(Generator.Ist);
        return new DateTimeOffset(ist.Year, ist.Month, ist.Day, ist.Hour, 0, 0, Generator.Ist);
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync(cancel);
    }
}
