using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Publishes committed outbox rows to the per-site change feed (ADR 0015 S6, LLD §5), as the system role.
/// <para>
/// Single sender: each batch runs in one transaction that first takes or renews the lease row and keeps it locked until
/// commit. Another dispatcher's takeover has to update that row, so it waits for the running batch to finish, then sees
/// the lease renewed (or, if it lapsed, takes it over and finds those rows already dispatched). Batches never overlap,
/// and the feed row and the outbox row's <c>dispatched_at</c> commit together, so nothing reaches the feed twice
/// (<c>change_feed.outbox_id</c> is unique as a backstop). The lease expiry uses the database clock, shared by all instances.
/// </para>
/// <para>
/// A message whose handler throws is rolled back to its savepoint, retried with backoff (1 s doubling to 5 min) without
/// holding up later ones, and dead-lettered after 10 attempts. Scheduling times come from the injected clock.
/// </para>
/// <para>
/// After commit, the batch's feed rows go to each <see cref="IChangePublisher"/> (the live hub), so a screen never shows an
/// uncommitted change (ADR 0010). A push that throws is kept and retried before the next batch, up to
/// <see cref="MaxAttempts"/> times, then logged as an error; screens still get the change by catch-up from the feed.
/// </para>
/// </summary>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, IEnumerable<IChangePublisher> publishers, ILogger<OutboxDispatcher> logger)
{
    public const int BatchSize = 100;
    public const int MaxAttempts = 10;
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);

    /// <summary>Change-feed rows and dispatched outbox rows are kept 7 days (review N6); an older <c>since</c> gets 410.</summary>
    public static readonly TimeSpan FeedRetention = TimeSpan.FromDays(7);

    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    private readonly IChangePublisher[] _publishers = [.. publishers];
    private readonly ConcurrentQueue<(IChangePublisher Publisher, IReadOnlyList<FeedChange> Changes, int Attempts)> _unpublished = new();

    /// <summary>This instance's lease holder id.</summary>
    public Guid Holder { get; } = ids.NewId();

    /// <summary>Dispatches up to <see cref="BatchSize"/> due messages; null when another dispatcher holds the lease.</summary>
    public async Task<int?> DispatchBatchAsync(CancellationToken cancellationToken)
    {
        await RetryPushesAsync(cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancellationToken);
        if (!await TakeLeaseAsync(transaction, cancellationToken))
        {
            return null;
        }

        var handlers = scope.ServiceProvider.GetServices<IOutboxHandler>().ToArray();
        var dispatched = new List<FeedChange>();
        foreach (var message in await DueMessagesAsync(transaction, cancellationToken))
        {
            await transaction.Transaction.SaveAsync("message", cancellationToken);
            try
            {
                foreach (var handler in handlers)
                {
                    await handler.HandleAsync(message, transaction, cancellationToken);
                }

                dispatched.Add(await AppendToFeedAsync(transaction, message, cancellationToken));
                await transaction.Transaction.ReleaseAsync("message", cancellationToken);
            }
            // Only a stop request ends the batch; a handler's own timeout (TaskCanceledException) is that message's failure.
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                await transaction.Transaction.RollbackAsync("message", cancellationToken);
                await RecordFailureAsync(transaction, message, exception, cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        if (dispatched.Count > 0)
        {
            foreach (var publisher in _publishers)
            {
                if (_unpublished.Any(p => p.Publisher == publisher))
                {
                    _unpublished.Enqueue((publisher, dispatched, 0)); // behind its earlier changes, so screens get them in version order
                }
                else
                {
                    await PushAsync(publisher, dispatched, 0, cancellationToken);
                }
            }
        }

        return dispatched.Count;
    }

    private async Task RetryPushesAsync(CancellationToken cancellationToken)
    {
        // Oldest first; once a publisher fails this round, its later changes wait too, so they never overtake.
        var failed = new HashSet<IChangePublisher>();
        for (var pending = _unpublished.Count; pending > 0 && _unpublished.TryDequeue(out var push); pending--)
        {
            if (failed.Contains(push.Publisher))
            {
                _unpublished.Enqueue(push);
            }
            else if (!await PushAsync(push.Publisher, push.Changes, push.Attempts, cancellationToken))
            {
                failed.Add(push.Publisher);
            }
        }
    }

    /// <summary>False when the push failed and was queued again.</summary>
    private async Task<bool> PushAsync(IChangePublisher publisher, IReadOnlyList<FeedChange> changes, int attempts, CancellationToken cancellationToken)
    {
        try
        {
            await publisher.PublishAsync(changes, cancellationToken);
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            if (attempts + 1 < MaxAttempts)
            {
                _unpublished.Enqueue((publisher, changes, attempts + 1));
                logger.LogWarning("Live push failed ({ExceptionType}); retrying with the next batch", exception.GetType().Name);
                return false;
            }
            else
            {
                logger.LogError("Live push of {Count} changes abandoned after {Attempts} attempts ({ExceptionType}); screens catch up from the feed",
                    changes.Count, MaxAttempts, exception.GetType().Name);
                return true;
            }
        }
    }

    /// <summary>Deletes expired idempotency receipts (30 days), and feed and dispatched outbox rows older than 7 days.</summary>
    public async Task PruneAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancellationToken);
        var now = time.GetUtcNow();
        foreach (var (sql, cutoff) in new[]
        {
            ("delete from platform.command_receipt where expires_at < $1", now),
            ("delete from platform.change_feed where at < $1", now - FeedRetention),
            ("delete from platform.outbox where dispatched_at < $1", now - FeedRetention),
        })
        {
            await using var command = transaction.CreateCommand(sql, cutoff);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<bool> TakeLeaseAsync(RequestTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = transaction.CreateCommand("""
            insert into platform.dispatcher_lease as lease (name, holder, expires_at)
            values ('outbox', $1, clock_timestamp() + $2)
            on conflict (name) do update set holder = excluded.holder, expires_at = excluded.expires_at
             where lease.holder = excluded.holder or lease.expires_at < clock_timestamp()
            """, Holder, LeaseDuration);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private async Task<List<OutboxMessage>> DueMessagesAsync(RequestTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = transaction.CreateCommand("""
            select id, site_id, type, entity, entity_id, payload::text, occurred_at, attempts
              from platform.outbox
             where dispatched_at is null and dead_lettered_at is null and (next_attempt_at is null or next_attempt_at <= $1)
             order by seq
             limit $2
               for update
            """, time.GetUtcNow(), BatchSize);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var messages = new List<OutboxMessage>();
        while (await reader.ReadAsync(cancellationToken))
        {
            messages.Add(new OutboxMessage(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(6), reader.GetInt32(7)));
        }

        return messages;
    }

    /// <summary>
    /// Takes the site's next feed version, writes the feed row and marks the message dispatched. The feed row's time is the
    /// dispatch time, so it rises with the version and pruning by time never leaves a gap below a kept version.
    /// </summary>
    private async Task<FeedChange> AppendToFeedAsync(RequestTransaction transaction, OutboxMessage message, CancellationToken cancellationToken)
    {
        await using var command = transaction.CreateCommand("""
            with next as (
              insert into platform.feed_version as feed (site_id, version) values ($1, 1)
              on conflict (site_id) do update set version = feed.version + 1
              returning version),
            sent as (
              update platform.outbox set dispatched_at = $7, attempts = attempts + 1 where id = $2)
            insert into platform.change_feed (site_id, version, outbox_id, type, entity, entity_id, change, at)
            select $1, version, $2, $3, $4, $5, $6::jsonb, $7 from next
            returning version
            """,
            message.SiteId, message.Id, message.Type, message.Entity, message.EntityId, message.Payload, time.GetUtcNow());
        var version = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        return new FeedChange(message.SiteId, version, message.Type, message.Entity, message.EntityId, message.Payload);
    }

    private async Task RecordFailureAsync(RequestTransaction transaction, OutboxMessage message, Exception exception, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var backoff = TimeSpan.FromSeconds(Math.Min(Math.Pow(2, message.Attempts), MaxBackoff.TotalSeconds));
        await using var command = transaction.CreateCommand("""
            update platform.outbox
               set attempts = attempts + 1, last_error = $2, next_attempt_at = $3,
                   dead_lettered_at = case when attempts + 1 >= $4 then $5 end
             where id = $1
            """, message.Id, exception.GetType().Name, now + backoff, MaxAttempts, now);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>
/// Runs the dispatcher: a batch as soon as <see cref="OutboxListener"/> hears a commit, at once again while batches are full,
/// and at least every second (<c>Outbox__PollSeconds</c>), which also finds retries that fell due and any wake-up that was
/// lost. Prunes hourly.
/// </summary>
internal sealed class OutboxDispatcherService(
    OutboxDispatcher dispatcher, OutboxWake wake, TimeProvider time, IConfiguration configuration, ILogger<OutboxDispatcherService> logger)
    : BackgroundService
{
    private readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(configuration.GetValue("Outbox:PollSeconds", 1));
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextPrune = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (time.GetUtcNow() >= nextPrune)
            {
                // A failed prune waits for the next interval and never holds up dispatch.
                nextPrune = time.GetUtcNow() + PruneInterval;
                try
                {
                    await dispatcher.PruneAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Platform pruning failed; retrying in an hour");
                }
            }

            int? dispatched = null;
            try
            {
                dispatched = await dispatcher.DispatchBatchAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Outbox dispatch failed; retrying after the poll interval");
            }

            if (dispatched != OutboxDispatcher.BatchSize)
            {
                await wake.WaitAsync(_pollInterval, time, stoppingToken);
            }
        }
    }
}
