using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// Puts arrivals on the re-triage list as they become due (LLD §4.3): every open, triaged arrival (any status but closed,
/// so one wrongly flagged brought dead stays covered; a decided patient still in the ED too, except after a death decision, ADR 0025) whose due time is within 5 minutes or past gets one <c>RetriageDue</c>
/// change per due time, recorded in <c>triage.retriage_notice</c> (its key stops a repeat, also across instances).
/// Runs as the system role across sites; each change goes to its own site's feed.
/// <para>
/// Fails safe (CONTRIBUTING.md) through <see cref="RetriageTimer.EffectiveDue"/>, the due time <c>GET /board/retriage</c> also uses;
/// an unknown status counts as open.
/// </para>
/// </summary>
internal sealed class RetriageDueChecker(IServiceScopeFactory scopes, TimeProvider time) : IRetriageDueChecker
{
    public async Task<int> CheckOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        var outbox = scope.ServiceProvider.GetRequiredService<Outbox>();
        await transaction.BeginSystemAsync(cancellationToken);
        var now = time.GetUtcNow();
        var due = new List<(Guid ArrivalId, Guid SiteId, string? Zone, DateTimeOffset DueAt)>();
        await using (var command = transaction.CreateCommand("""
            select arrival_id, site_id, current_zone, next_retriage_due_at, current_zone_at from triage.arrival_state
             where status is distinct from 'closed' and (latest_triage_id is not null or next_retriage_due_at is not null)
               and not (status = 'decided' and current_zone is not distinct from 'black')
            """))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var dueAt = RetriageTimer.EffectiveDue(
                    reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3), reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4));
                if (dueAt <= now + RetriageTimer.DueSoon)
                {
                    due.Add((reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetString(2), dueAt));
                }
            }
        }

        var emitted = 0;
        foreach (var (arrivalId, siteId, zone, dueAt) in due)
        {
            await using var notice = transaction.CreateCommand("""
                insert into triage.retriage_notice (arrival_id, due_at, site_id, notified_at) values ($1, $2, $3, $4) on conflict do nothing
                """, arrivalId, dueAt, siteId, now);
            if (await notice.ExecuteNonQueryAsync(cancellationToken) == 1)
            {
                await outbox.EnqueueAsync(new OutboxEvent(siteId, "RetriageDue", "arrival", arrivalId.ToString(),
                    new RetriageDueChange(arrivalId, dueAt, RetriageTimer.State(dueAt, now), zone)), cancellationToken);
                emitted++;
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return emitted;
    }
}

/// <summary>Runs the check every 30 s (<c>RetriageChecker:Enabled=false</c> stops it; tests run it by hand).</summary>
internal sealed class RetriageDueCheckerService(IRetriageDueChecker checker, ILogger<RetriageDueCheckerService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await checker.CheckOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Re-triage due check failed; retrying in 30 s");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue("RetriageChecker:Enabled", true);
}
