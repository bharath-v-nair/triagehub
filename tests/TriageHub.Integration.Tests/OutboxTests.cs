using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Integration.Tests;

/// <summary>ADR 0002, ADR 0015 S6, LLD §5, review N6: outbox rows in the request transaction; one lease-holding dispatcher feeds each site.</summary>
public class OutboxTests(PostgresFixture postgres) : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private PlatformHost _host = null!;
    private readonly ControlledHandler _handler = new();
    private RecordingPublisher _publisher = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await postgres.CreateDatabaseAsync("outbox", migrateAndSeed: true);
        _publisher = new RecordingPublisher(_database.Superuser);
        _host = await PlatformHost.StartAsync(_database, services => services.AddSingleton<IOutboxHandler>(_handler).AddSingleton<IChangePublisher>(_publisher));
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    private OutboxDispatcher Dispatcher => _host.Services.GetRequiredService<OutboxDispatcher>();

    private OutboxDispatcher NewDispatcher() => ActivatorUtilities.CreateInstance<OutboxDispatcher>(_host.Services);

    [Fact]
    public async Task The_outbox_row_commits_with_the_change()
    {
        using var response = await _host.Client.SendAsync(PlatformHost.NewNote(Guid.CreateVersion7(), Seed.Site1), Cancel);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1L, await Sql.CountAsync(_database.Superuser, "test.note"));
        Assert.Equal($"{Seed.Site1}|NoteAdded|test.note", await Sql.ScalarAsync<string>(_database.Superuser,
            "select site_id || '|' || type || '|' || entity from platform.outbox"));
    }

    [Fact]
    public async Task A_failed_request_leaves_no_outbox_row()
    {
        var body = new NoteBody("chest pain", "Synthetic Person");
        using var response = await _host.Client.SendAsync(
            PlatformHost.Write(HttpMethod.Post, "/api/v1/failing-notes", Guid.CreateVersion7(), Seed.Site1, body), Cancel);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0L, await Sql.CountAsync(_database.Superuser, "test.note"));
        Assert.Equal(0L, await Sql.CountAsync(_database.Superuser, "platform.outbox"));
    }

    [Fact]
    public async Task Only_a_commit_wakes_a_listening_dispatcher()
    {
        await using var listener = new Npgsql.NpgsqlConnection(_database.System);
        await listener.OpenAsync(Cancel);
        await using (var listen = new Npgsql.NpgsqlCommand($"listen {Outbox.WakeChannel}", listener))
        {
            await listen.ExecuteNonQueryAsync(Cancel);
        }

        using var failed = await _host.Client.SendAsync(
            PlatformHost.Write(HttpMethod.Post, "/api/v1/failing-notes", Guid.CreateVersion7(), Seed.Site1, new NoteBody("chest pain", "Synthetic Person")), Cancel);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.False(await listener.WaitAsync(TimeSpan.FromMilliseconds(500), Cancel));

        await AddNotesAsync(Seed.Site1, 1);
        Assert.True(await listener.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
    }

    [Fact]
    public async Task The_app_role_can_add_to_the_outbox_but_not_read_or_change_it()
    {
        foreach (var sql in new[] { "select count(*) from platform.outbox", "delete from platform.outbox", "update platform.outbox set attempts = 0" })
        {
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ScalarAsync<object>(_database.App, sql, Sql.SiteScope(Seed.Site1)));
            Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }

    [Fact]
    public async Task The_dispatcher_feeds_each_site_in_order_with_its_own_versions_once()
    {
        await AddNotesAsync(Seed.Site1, 2);
        await AddNotesAsync(Seed.Site2, 1);

        Assert.Equal(3, await Dispatcher.DispatchBatchAsync(Cancel));
        Assert.Equal(0, await Dispatcher.DispatchBatchAsync(Cancel));

        Assert.Equal($"{Seed.Site1}:1,{Seed.Site1}:2,{Seed.Site2}:1", await Sql.ScalarAsync<string>(_database.Superuser,
            "select string_agg(site_id || ':' || version, ',' order by site_id, version) from platform.change_feed"));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(_database.Superuser, "select count(*) from platform.outbox where dispatched_at is null"));
        Assert.Equal(1L, await Sql.CountAsync(_database.App, "platform.change_feed", Sql.SiteScope(Seed.Site2)));
    }

    [Fact]
    public async Task Changes_are_pushed_after_commit_and_a_failed_push_is_retried_before_the_next_batch()
    {
        await AddNotesAsync(Seed.Site1, 2);
        _publisher.FailuresLeft = 1;

        Assert.Equal(2, await Dispatcher.DispatchBatchAsync(Cancel));
        Assert.Empty(_publisher.Pushed);
        Assert.Equal(0, await Dispatcher.DispatchBatchAsync(Cancel));

        Assert.Equal([1L, 2L], _publisher.Pushed.Select(c => c.Version));
        Assert.All(_publisher.Pushed, c => Assert.Equal(Seed.Site1, c.SiteId));
        Assert.Equal([2L, 2L], _publisher.CommittedRowsSeen); // the feed rows were committed before each push attempt
    }

    [Fact]
    public async Task A_second_dispatcher_does_nothing_while_the_lease_is_held_and_takes_over_when_it_expires()
    {
        await AddNotesAsync(Seed.Site1, 1);
        Assert.Equal(1, await Dispatcher.DispatchBatchAsync(Cancel));
        await AddNotesAsync(Seed.Site1, 1);
        var second = NewDispatcher();

        Assert.Null(await second.DispatchBatchAsync(Cancel));
        Assert.Equal(1L, await Sql.CountAsync(_database.Superuser, "platform.change_feed"));

        await Sql.ExecuteAsync(_database.Superuser, "update platform.dispatcher_lease set expires_at = now() - interval '1 second'");
        Assert.Equal(1, await second.DispatchBatchAsync(Cancel));
        Assert.Null(await Dispatcher.DispatchBatchAsync(Cancel));
        Assert.Equal(second.Holder, await Sql.ScalarAsync<Guid>(_database.Superuser, "select holder from platform.dispatcher_lease"));
    }

    [Fact]
    public async Task A_takeover_waits_for_the_running_batch_so_nothing_is_sent_twice()
    {
        Assert.Equal(0, await Dispatcher.DispatchBatchAsync(Cancel)); // the lease row now exists, so a batch locks it
        await AddNotesAsync(Seed.Site1, 3);
        _handler.Block = true;

        // The first batch holds the lease row while its handler is blocked; then its lease runs out.
        var firstBatch = Dispatcher.DispatchBatchAsync(Cancel);
        await _handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        await using (var expire = new Npgsql.NpgsqlConnection(_database.Superuser))
        {
            await expire.OpenAsync(Cancel);
            await using var command = new Npgsql.NpgsqlCommand("set lock_timeout = '200ms'; update platform.dispatcher_lease set expires_at = now() - interval '1 second'", expire);
            var locked = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => command.ExecuteNonQueryAsync(Cancel));
            Assert.Equal(Npgsql.PostgresErrorCodes.LockNotAvailable, locked.SqlState);
        }

        var takeover = NewDispatcher().DispatchBatchAsync(Cancel);
        await IdempotencyTests.WaitUntilAsync(async () => await Sql.ScalarAsync<long>(_database.Superuser,
            "select count(*) from pg_stat_activity where wait_event_type = 'Lock' and usename = 'triagehub_system' and datname = current_database()") == 1);
        _handler.Release.SetResult();

        Assert.Equal(3, await firstBatch);
        Assert.Null(await takeover);
        Assert.Equal(3L, await Sql.CountAsync(_database.Superuser, "platform.change_feed"));
        Assert.Equal(3L, await Sql.ScalarAsync<long>(_database.Superuser, "select count(distinct outbox_id) from platform.change_feed"));
    }

    [Fact]
    public async Task A_failing_message_is_retried_later_without_holding_up_the_rest_and_dead_lettered_after_ten_attempts()
    {
        await AddNotesAsync(Seed.Site1, 2);
        var failingId = await Sql.ScalarAsync<Guid>(_database.Superuser, "select id from platform.outbox order by seq limit 1");
        _handler.FailFor = failingId;

        Assert.Equal(1, await Dispatcher.DispatchBatchAsync(Cancel));
        Assert.Equal("1|true|false|InvalidOperationException", await Sql.ScalarAsync<string>(_database.Superuser, $"""
            select attempts || '|' || (next_attempt_at > '{TestClock.Start:O}') || '|' || (dispatched_at is not null) || '|' || last_error
              from platform.outbox where id = '{failingId}'
            """));
        Assert.Equal(0, await Dispatcher.DispatchBatchAsync(Cancel)); // not due yet

        await Sql.ExecuteAsync(_database.Superuser, $"update platform.outbox set attempts = 9, next_attempt_at = null where id = '{failingId}'");
        Assert.Equal(0, await Dispatcher.DispatchBatchAsync(Cancel));
        Assert.Equal("10|true", await Sql.ScalarAsync<string>(_database.Superuser,
            $"select attempts || '|' || (dead_lettered_at is not null) from platform.outbox where id = '{failingId}'"));

        await Sql.ExecuteAsync(_database.Superuser, $"update platform.outbox set next_attempt_at = null where id = '{failingId}'");
        Assert.Equal(0, await Dispatcher.DispatchBatchAsync(Cancel)); // dead letters are never retried
        Assert.Equal(1L, await Sql.CountAsync(_database.Superuser, "platform.change_feed"));
    }

    [Fact]
    public async Task A_handler_timeout_fails_only_its_message()
    {
        await AddNotesAsync(Seed.Site1, 2);
        var failingId = await Sql.ScalarAsync<Guid>(_database.Superuser, "select id from platform.outbox order by seq limit 1");
        _handler.FailFor = failingId;
        _handler.Failure = () => new TaskCanceledException("Synthetic HTTP timeout");

        Assert.Equal(1, await Dispatcher.DispatchBatchAsync(Cancel));
        Assert.Equal("1|TaskCanceledException", await Sql.ScalarAsync<string>(_database.Superuser,
            $"select attempts || '|' || last_error from platform.outbox where id = '{failingId}'"));
    }

    [Fact]
    public async Task Retention_keeps_receipts_30_days_and_the_feed_and_sent_outbox_7_days_by_the_injected_clock()
    {
        await AddNotesAsync(Seed.Site1, 1);
        await Dispatcher.DispatchBatchAsync(Cancel);
        await Sql.ExecuteAsync(_database.Superuser, $"""
            update platform.command_receipt set received_at = '{TestClock.Start:O}', expires_at = '{TestClock.Start.AddDays(30):O}';
            update platform.change_feed set at = '{TestClock.Start:O}';
            update platform.outbox set dispatched_at = '{TestClock.Start:O}';
            """);

        _host.Clock.Now = TestClock.Start.AddDays(7).AddMinutes(-1);
        await Dispatcher.PruneAsync(Cancel);
        Assert.Equal("1|1|1", await CountsAsync());

        _host.Clock.Now = TestClock.Start.AddDays(7).AddMinutes(1);
        await Dispatcher.PruneAsync(Cancel);
        Assert.Equal("1|0|0", await CountsAsync());

        _host.Clock.Now = TestClock.Start.AddDays(30).AddMinutes(1);
        await Dispatcher.PruneAsync(Cancel);
        Assert.Equal("0|0|0", await CountsAsync());

        Task<string> CountsAsync() => Sql.ScalarAsync<string>(_database.Superuser, """
            select (select count(*) from platform.command_receipt) || '|' || (select count(*) from platform.change_feed)
                   || '|' || (select count(*) from platform.outbox)
            """);
    }

    [Fact]
    public async Task The_feed_version_keeps_counting_after_old_feed_rows_are_pruned()
    {
        await AddNotesAsync(Seed.Site1, 1);
        await Dispatcher.DispatchBatchAsync(Cancel);
        await Sql.ExecuteAsync(_database.Superuser, "delete from platform.change_feed");
        await AddNotesAsync(Seed.Site1, 1);
        await Dispatcher.DispatchBatchAsync(Cancel);

        Assert.Equal(2L, await Sql.ScalarAsync<long>(_database.Superuser, "select version from platform.change_feed"));
    }

    private async Task AddNotesAsync(Guid siteId, int count)
    {
        for (var i = 0; i < count; i++)
        {
            using var response = await _host.Client.SendAsync(PlatformHost.NewNote(Guid.CreateVersion7(), siteId, $"note {i}"), Cancel);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
    }

    /// <summary>A handler a test can block once or make fail for one message.</summary>
    private sealed class ControlledHandler : IOutboxHandler
    {
        public bool Block { get; set; }

        public Guid? FailFor { get; set; }

        public Func<Exception> Failure { get; set; } = () => new InvalidOperationException("Synthetic handler failure");

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task HandleAsync(OutboxMessage message, RequestTransaction transaction, CancellationToken cancellationToken)
        {
            if (message.Id == FailFor)
            {
                throw Failure();
            }

            if (Block)
            {
                Block = false;
                Entered.SetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
        }
    }
}

/// <summary>Records pushes; can fail a set number of times; notes how many feed rows were committed when it was called.</summary>
internal sealed class RecordingPublisher(string superuser) : IChangePublisher
{
    private readonly Lock _lock = new();

    public int FailuresLeft { get; set; }

    public List<FeedChange> Pushed { get; } = [];

    public List<long> CommittedRowsSeen { get; } = [];

    public async Task PublishAsync(IReadOnlyList<FeedChange> changes, CancellationToken cancellationToken)
    {
        var committed = await Sql.ScalarAsync<long>(superuser, "select count(*) from platform.change_feed");
        lock (_lock)
        {
            CommittedRowsSeen.Add(committed);
            if (FailuresLeft-- > 0)
            {
                throw new InvalidOperationException("push failed");
            }

            Pushed.AddRange(changes);
        }
    }
}
