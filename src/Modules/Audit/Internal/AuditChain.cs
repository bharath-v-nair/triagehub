using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Audit.Contracts;

namespace TriageHub.Modules.Audit.Internal;

/// <summary>
/// Links audit rows into one chain per site and checks the chains (ADR 0038). The work is done by functions in the database,
/// which own the rights to read the log: the API's roles still cannot read or change it.
/// </summary>
internal sealed class AuditChain(IServiceScopeFactory scopes, DatabaseConnections connections, TimeProvider time, ILogger<AuditChain> logger) : IAuditChain
{
    public const int Batch = 2000;
    private const int MaxBatches = 25;

    /// <summary>A nightly check that is this late did not run: the log is then not known to be fine.</summary>
    private static readonly TimeSpan Stale = TimeSpan.FromHours(26);

    /// <summary>Links the rows written since the last run; a second instance that is already linking makes this a no-op.</summary>
    public async Task<int> LinkAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        for (var i = 0; i < MaxBatches; i++)
        {
            var linked = await ScalarAsync<int>("select audit.link_rows($1)", cancellationToken, Batch);
            total += linked;
            if (linked < Batch)
            {
                break;
            }
        }

        return total;
    }

    /// <summary>
    /// Checks every row and link and stores the result. Two instances may both find a check due: the second waits, then checks once more.
    /// </summary>
    /// <returns>The number of problems found.</returns>
    public async Task<int> CheckAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancellationToken);
        int problems;
        await using (var check = transaction.CreateCommand("select audit.check_chains($1)", time.GetUtcNow()))
        {
            check.CommandTimeout = 600;
            problems = (int)(await check.ExecuteScalarAsync(cancellationToken))!;
        }

        await transaction.CommitAsync(cancellationToken);
        if (problems > 0)
        {
            logger.LogCritical("The audit log or its chain was changed: {Problems} problems. See the runbook, audit chain", problems);
        }

        return problems;
    }

    /// <summary>
    /// Logs each chain's last link: a log kept elsewhere is then a witness that someone with full rights on this database cannot
    /// rewrite. What was added and removed again between two of these lines is not seen.
    /// </summary>
    public async Task LogHeadsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancellationToken);
        await using var heads = transaction.CreateCommand("select chain, seq, encode(link_hash, 'hex') from audit.chain_heads() order by chain");
        await using var reader = await heads.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            logger.LogInformation("Audit chain head: chain {Chain} seq {Seq} hash {Hash}", reader.GetGuid(0), reader.GetInt64(1), reader.GetString(2));
        }
    }

    public async Task<DateTimeOffset?> LastCheckAsync(CancellationToken cancellationToken) => (await LastAsync(cancellationToken))?.At;

    public async Task<AuditChainStatus> StatusAsync(CancellationToken cancellationToken) => await LastAsync(cancellationToken) switch
    {
        // Found once stays found: a later check that passes does not clear it, a person does (runbook, section 7).
        { Open: true } broken => new("broken", broken.At),
        // A time in the future comes from a wrong clock; it must not count as a check for as long as the clock was ahead.
        { } last when time.GetUtcNow() - last.At < Stale && !InFuture(last.At, time.GetUtcNow()) => new("ok", last.At),
        var none => new("unknown", none?.At),
    };

    public static bool InFuture(DateTimeOffset checkedAt, DateTimeOffset now) => checkedAt > now + TimeSpan.FromMinutes(5);

    // The last one stored, not the latest time: one check with a wrong clock would hide every later one.
    private async Task<(DateTimeOffset At, bool Open)?> LastAsync(CancellationToken cancellationToken)
    {
        await using var command = connections.Live.CreateCommand("select at, exists (select 1 from audit.chain_check where problems > 0 and closed_at is null) from audit.chain_check order by id desc limit 1");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetFieldValue<DateTimeOffset>(0), reader.GetBoolean(1)) : null;
    }

    private async Task<T> ScalarAsync<T>(string sql, CancellationToken cancellationToken, params object[] values)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancellationToken);
        await using var command = transaction.CreateCommand(sql, values);
        var result = (T)(await command.ExecuteScalarAsync(cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}

/// <summary>Links every 30 s, logs the heads every hour and checks once a night at 02:30 IST (<c>AuditChain:Enabled=false</c> stops both).</summary>
internal sealed class AuditChainService(AuditChain chain, TimeProvider time, ILogger<AuditChainService> logger) : BackgroundService
{
    private static readonly TimeSpan Ist = new(5, 30, 0);
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private DateTimeOffset _nextHeads;
    private DateTimeOffset _nextTry;

    public static bool Enabled(IConfiguration configuration) => configuration.GetValue("AuditChain:Enabled", true);

    /// <summary>Due when the last check was before the latest 02:30 IST, or there was none: a server that slept catches up.</summary>
    public static bool IsDue(DateTimeOffset? lastCheck, DateTimeOffset now)
    {
        var latest = new DateTimeOffset(now.ToOffset(Ist).Date.AddMinutes(150), Ist);
        latest = latest > now ? latest.AddDays(-1) : latest;
        return lastCheck is not { } last || last < latest || AuditChain.InFuture(last, now);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            do
            {
                // Each on its own: when linking fails, the heads and above all the check still have to run.
                await TryAsync("link", () => chain.LinkAsync(stoppingToken));
                var now = time.GetUtcNow();
                if (now >= _nextHeads)
                {
                    _nextHeads = now + Hour;
                    await TryAsync("heads", () => chain.LogHeadsAsync(stoppingToken));
                }

                await TryAsync("check", async () =>
                {
                    if (now >= _nextTry && IsDue(await chain.LastCheckAsync(stoppingToken), now))
                    {
                        // Set first: a check that fails or takes too long is tried again after an hour, not at every tick.
                        _nextTry = now + Hour;
                        await chain.CheckAsync(stoppingToken);
                    }
                });
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task TryAsync(string step, Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Rows keep waiting in the queue; the next tick tries again. Type only: a database message can quote a value.
            logger.LogError("Audit chain {Step} failed: {ExceptionType}", step, e.GetType().Name);
        }
    }
}
