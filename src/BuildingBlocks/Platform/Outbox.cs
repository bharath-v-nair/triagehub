using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>An event to publish after commit. <paramref name="Payload"/> is serialised to JSON; ids only, never names (N23).</summary>
public sealed record OutboxEvent(Guid SiteId, string Type, string Entity, string EntityId, object Payload);

/// <summary>An outbox row as the dispatcher hands it to each <see cref="IOutboxHandler"/>.</summary>
public sealed record OutboxMessage(Guid Id, Guid SiteId, string Type, string Entity, string EntityId, string Payload, DateTimeOffset OccurredAt, int Attempts);

/// <summary>
/// Work done for each outbox message inside the dispatcher's transaction, before the change-feed row is written
/// (for example the eHealth summary sender, LLD §5). A throw rolls back that message only; it is retried later.
/// </summary>
public interface IOutboxHandler
{
    Task HandleAsync(OutboxMessage message, RequestTransaction transaction, CancellationToken cancellationToken);
}

/// <summary>
/// Adds events to <c>platform.outbox</c> on the request connection, in the request transaction (ADR 0002, ADR 0015 B8):
/// an event exists exactly when the change that raised it commits. The dispatcher publishes it afterwards.
/// The same statement raises <see cref="WakeChannel"/>: PostgreSQL delivers it only when the transaction commits (a rollback
/// wakes nobody) and once per transaction, to the dispatcher of every API instance.
/// </summary>
public sealed class Outbox(RequestTransaction transaction, IIdGenerator ids, TimeProvider time)
{
    /// <summary>The NOTIFY channel <see cref="OutboxListener"/> hears. It carries no payload: the outbox rows are the truth.</summary>
    public const string WakeChannel = "triagehub_outbox";

    /// <summary>camelCase, so a payload record and an anonymous payload store the same field names.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task EnqueueAsync(OutboxEvent outboxEvent, CancellationToken cancellationToken)
    {
        await using var command = transaction.CreateCommand("""
            with added as (
              insert into platform.outbox (id, site_id, type, entity, entity_id, payload, occurred_at)
              values ($1, $2, $3, $4, $5, $6, $7))
            select pg_notify($8, '')
            """,
            ids.NewId(), outboxEvent.SiteId, outboxEvent.Type, outboxEvent.Entity, outboxEvent.EntityId,
            new NpgsqlParameter { Value = JsonSerializer.Serialize(outboxEvent.Payload, Json), NpgsqlDbType = NpgsqlDbType.Jsonb },
            time.GetUtcNow(), WakeChannel);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
