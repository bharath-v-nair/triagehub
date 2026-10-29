using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Modules.Integration.Internal;

/// <summary>
/// Sends queued visit summaries (LLD §4.9, §5) as the system role across sites, in three steps so no row lock is held
/// while eHealth is called (the outbox handler that queues summaries never waits on an outage): claim due rows in a short
/// transaction (<c>skip locked</c>, pushed back by <see cref="ClaimLease"/> so another instance leaves them), send each
/// with a 2 s timeout outside any transaction, then record the outcomes in a second one. A crash before the record step
/// resends after the lease, with the same summary id as eHealth's idempotency key. A failure is kept with its attempt
/// count and retried with backoff (1 s doubling to 5 min); after <see cref="MaxAttempts"/> the summary is <c>failed</c>:
/// kept and shown, never dropped (the runtime roles cannot delete it), until a doctor re-queues it.
/// </summary>
internal sealed class EhealthSummarySender(IServiceScopeFactory scopes, IEhealthVisitSummary adapter, TimeProvider time, ILogger<EhealthSummarySender> logger)
    : IEhealthSummarySender
{
    public const int MaxAttempts = 10;
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(1);
    private const int BatchSize = 20;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    public async Task<int> SendDueAsync(CancellationToken cancellationToken)
    {
        var claimed = await ClaimAsync(cancellationToken);
        var outcomes = new List<(Guid Id, string? AdapterRef, string? Error)>();
        foreach (var (id, uhid, payload) in claimed)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                outcomes.Add((id, await adapter.SendAsync(id, uhid, JsonNode.Parse(payload)!.AsObject(), timeout.Token), null));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                outcomes.Add((id, null, exception.GetType().Name));
            }
        }

        await RecordAsync(outcomes, cancellationToken);
        return claimed.Count;
    }

    private async Task<List<(Guid Id, string Uhid, string Payload)>> ClaimAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
        var now = time.GetUtcNow();
        var due = await db.VisitSummaries.FromSql($"""
            select * from integration.ehealth_visit_summary
             where status = 'queued' and uhid is not null and next_attempt_at <= {now}
             order by next_attempt_at limit {BatchSize} for update skip locked
            """).ToListAsync(cancellationToken);
        foreach (var summary in due)
        {
            summary.NextAttemptAt = now + ClaimLease;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return [.. due.Select(s => (s.Id, s.Uhid!, s.Payload))];
    }

    private async Task RecordAsync(List<(Guid Id, string? AdapterRef, string? Error)> outcomes, CancellationToken cancellationToken)
    {
        if (outcomes.Count == 0)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
        var now = time.GetUtcNow();
        var ids = outcomes.Select(o => o.Id).ToArray();
        var rows = (await db.VisitSummaries.FromSql($"select * from integration.ehealth_visit_summary where id = any ({ids}) for update").ToListAsync(cancellationToken))
            .ToDictionary(s => s.Id);
        foreach (var (id, adapterRef, error) in outcomes)
        {
            if (rows.GetValueOrDefault(id) is not { Status: "queued" } summary)
            {
                continue;
            }

            summary.Attempts++;
            if (adapterRef is not null)
            {
                (summary.Status, summary.SentAt, summary.AdapterRef, summary.LastError) = ("sent", now, adapterRef, null);
                continue;
            }

            (summary.LastError, summary.NextAttemptAt) = (error, now + Backoff(summary.Attempts));
            if (summary.Attempts >= MaxAttempts)
            {
                summary.Status = "failed";
                logger.LogError("eHealth visit summary {SummaryId} failed after {Attempts} attempts ({Error}); kept until re-queued", summary.Id, summary.Attempts, error);
            }
            else
            {
                logger.LogWarning("eHealth visit summary {SummaryId} not sent (attempt {Attempts}, {Error})", summary.Id, summary.Attempts, error);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempts - 1), MaxBackoff.TotalSeconds));
}

/// <summary>Runs the sender every 5 s (<c>EhealthSender:Enabled=false</c> stops it; tests run it by hand).</summary>
internal sealed class EhealthSummarySenderService(IEhealthSummarySender sender, ILogger<EhealthSummarySenderService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await sender.SendDueAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "eHealth summary send pass failed; retrying in 5 s");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue("EhealthSender:Enabled", true);
}
