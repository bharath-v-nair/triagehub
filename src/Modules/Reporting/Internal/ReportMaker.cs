using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// Makes the reports that are missing and a new revision where late data changed one (ADR 0040), as the system role, in one
/// transaction. Making the same report twice changes nothing: the new content is compared with the last revision by its hash.
/// </summary>
internal sealed class ReportMaker(IServiceScopeFactory scopes, TimeProvider time, IIdGenerator ids)
{
    // Two servers, or a restart during a run: the second one finds the lock taken and leaves.
    private const string TryAlone = "select pg_try_advisory_xact_lock(hashtext('reporting.reports'))";

    // jsonb has one text form for one content, so equal content gives an equal hash. The page checks the same expression again.
    private const string Store = """
        insert into reporting.report (id, kind, site_id, period_from, period_to, revision, content, sha256, created_at)
        select $1, $2, $3::uuid, $4, $5, coalesce(last.revision, 0) + 1, made.content, made.sha256, $7
          from (select $6::jsonb as content, encode(sha256(convert_to($6::jsonb::text, 'UTF8')), 'hex') as sha256) made
          left join lateral (select r.revision, r.sha256 from reporting.report r
                              where r.kind = $2 and r.site_id is not distinct from $3::uuid and r.period_from = $4
                              order by r.revision desc limit 1) last on true
         where last.sha256 is distinct from made.sha256
        """;

    // The larger of the rollup and the arrivals of that day (ADR 0040): old days may keep only a sample of their arrivals, and an
    // arrival that came in after the rollup is missing in it.
    private const string DayRows = """
        select coalesce(s.day, a.day), greatest(s.arrivals, a.arrivals), greatest(s.triaged, a.triaged), s.complete, s.retriage_due, s.retriage_on_time
          from (select day, arrivals, triaged, complete, retriage_due, retriage_on_time from trial.site_day_summary where site_id = $1 and day <= $2) s
          full join (select (v.arrived_at at time zone 'Asia/Kolkata')::date as day, count(*)::int as arrivals,
                            count(*) filter (where exists (select 1 from triage.triage t where t.site_id = v.site_id and t.arrival_id = v.id))::int as triaged
                       from registration.arrival v
                      where v.site_id = $1 and not v.is_training and v.arrived_at < ($2::date + 1)::timestamp at time zone 'Asia/Kolkata'
                      group by 1) a on a.day = s.day
        """;

    // The same three dates as Trial control (ADR 0034), as they were known at the end of the period.
    private const string SwitchRow = """
        select (select min(p.planned_starts_on) from trial.site_mode_period p where p.site_id = $1 and p.planned_mode = 'triagehub'),
               (select c.to_date from trial.schedule_change c where c.site_id = $1 and c.status = 'approved' and c.kind = 'plan' and c.decided_at < $2
                 order by c.decided_at desc limit 1),
               (select c.to_date from trial.schedule_change c where c.site_id = $1 and c.status = 'approved' and c.kind = 'actual' and c.decided_at < $2
                 order by c.decided_at desc limit 1)
        """;

    private sealed record SiteData(Guid Id, string Code, string Name, Dictionary<DateOnly, DayFigure> Days, IReadOnlyList<Visit> Visits);

    /// <summary>When the last look finished; null when there was none, or when it found nothing to report on yet.</summary>
    public Task<DateTimeOffset?> LastAsync(CancellationToken cancel) => InSystemAsync(async transaction =>
    {
        await using var command = transaction.CreateCommand("select max(finished_at) from reporting.run where exists (select 1 from reporting.report)");
        return await command.ExecuteScalarAsync(cancel) is DateTime at ? new DateTimeOffset(at, TimeSpan.Zero) : (DateTimeOffset?)null;
    }, cancel);

    /// <summary>Returns how many reports and revisions it made; null when another run is at work.</summary>
    public Task<int?> MakeAsync(DateOnly today, CancellationToken cancel) => InSystemAsync<int?>(async transaction =>
    {
        await using (var alone = transaction.CreateCommand(TryAlone))
        {
            if (await alone.ExecuteScalarAsync(cancel) is not true)
            {
                return null;
            }
        }

        var periods = ReportPeriod.Due(today);
        var sites = await ReadAsync(transaction, periods, cancel);
        var made = 0;
        foreach (var period in periods)
        {
            if (period.Kind == ReportPeriod.Funder)
            {
                if (sites.Any(s => HasStarted(s, period)))
                {
                    made += await StoreAsync(transaction, period, null, await ProgressAsync(transaction, period, sites, cancel), cancel);
                }

                continue;
            }

            foreach (var site in sites.Where(s => HasStarted(s, period)))
            {
                made += await StoreAsync(transaction, period, site.Id, SiteReport.From(period, site.Code, site.Name, site.Days, site.Visits), cancel);
            }
        }

        await using var run = transaction.CreateCommand("insert into reporting.run (finished_at, made) values ($1, $2)", time.GetUtcNow(), made);
        await run.ExecuteNonQueryAsync(cancel);
        return made;
    }, cancel);

    /// <summary>A day without arrivals at a running site is worth a report; a day before its first arrival is not.</summary>
    private static bool HasStarted(SiteData site, ReportPeriod period) => site.Days.Values.Any(d => d.Arrivals > 0 && d.Day <= period.To);

    private static async Task<List<SiteData>> ReadAsync(RequestTransaction transaction, IReadOnlyList<ReportPeriod> periods, CancellationToken cancel)
    {
        List<(Guid Id, string Code, string Name)> sites = [];
        await using (var command = transaction.CreateCommand("select id, code, name from trial.site order by code"))
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                sites.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        var (from, to) = (periods.Min(p => p.From), periods.Max(p => p.To));
        List<SiteData> all = [];
        foreach (var (id, code, name) in sites)
        {
            Dictionary<DateOnly, DayFigure> days = [];
            await using (var command = transaction.CreateCommand(DayRows, id, to))
            {
                // Two years of a large hospital take longer than the usual 30 s limit allows for on a busy server.
                command.CommandTimeout = 300;
                await using var reader = await command.ExecuteReaderAsync(cancel);
                while (await reader.ReadAsync(cancel))
                {
                    var day = reader.GetFieldValue<DateOnly>(0);
                    days[day] = new(day, reader.GetInt32(1), reader.GetInt32(2), Count(reader, 3), Count(reader, 4), Count(reader, 5));
                }
            }

            all.Add(new(id, code, name, days, await FiguresQuery.VisitsAsync(transaction, id, ReportPeriod.StartOf(from), ReportPeriod.StartOf(to.AddDays(1)), cancel)));
        }

        return all;

        static int? Count(Npgsql.NpgsqlDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetInt32(i);
    }

    private static async Task<FunderReport> ProgressAsync(RequestTransaction transaction, ReportPeriod period, List<SiteData> sites, CancellationToken cancel)
    {
        List<SiteProgress> rows = [];
        foreach (var site in sites)
        {
            var month = site.Days.Values.Where(d => period.Holds(d.Day) && d.Arrivals > 0).ToList();
            var toDate = site.Days.Values.Where(d => d.Day <= period.To).Sum(d => d.Arrivals);
            await using var command = transaction.CreateCommand(SwitchRow, site.Id, ReportPeriod.StartOf(period.To.AddDays(1)).ToUniversalTime());
            await using var reader = await command.ExecuteReaderAsync(cancel);
            await reader.ReadAsync(cancel);
            var (locked, moved, switched) = (Date(reader, 0), Date(reader, 1), Date(reader, 2));
            rows.Add(new(site.Code, site.Name, locked, moved ?? locked, switched, month.Sum(d => d.Arrivals), toDate, month.Sum(d => d.Triaged),
                // Known only where every day has it: a missing count is "not known", never "complete".
                month.Count > 0 && month.All(d => d.Complete is not null) ? month.Sum(d => d.Complete!.Value) : null, month.Count));
        }

        return new(1, rows.Sum(r => r.Arrivals), rows.Sum(r => r.ArrivalsToDate), period.To.DayNumber - period.From.DayNumber + 1, rows);

        static DateOnly? Date(Npgsql.NpgsqlDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetFieldValue<DateOnly>(i);
    }

    private async Task<int> StoreAsync<T>(RequestTransaction transaction, ReportPeriod period, Guid? siteId, T content, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand(Store, ids.NewId(), period.Kind, siteId, period.From, period.To,
            JsonSerializer.Serialize(content, ReportJson.Options), time.GetUtcNow());
        return await command.ExecuteNonQueryAsync(cancel);
    }

    private async Task<T> InSystemAsync<T>(Func<RequestTransaction, Task<T>> work, CancellationToken cancel)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancel);
        var result = await work(transaction);
        await transaction.CommitAsync(cancel);
        return result;
    }
}

/// <summary>
/// Makes the reports each morning after 06:00 IST (<c>Reports:Enabled=false</c> stops it), when the night's last triages have
/// had time to arrive. It looks every five minutes, so a server that slept catches up when it wakes.
/// </summary>
internal sealed class MorningReports(ReportMaker maker, IDailyTotals totals, TimeProvider time, ILogger<MorningReports> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    /// <summary>The day that has begun for reports: before 06:00 IST it is still yesterday, so last night's report waits.</summary>
    public static DateOnly Today(DateTimeOffset now) => ReportPeriod.DayOf(now - ReportPeriod.ReadyAt);

    /// <summary>Due when the last look was before the latest 06:00 IST, or there was none.</summary>
    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) => last is not { } at || at < ReportPeriod.StartOf(Today(now)) + ReportPeriod.ReadyAt;

    /// <summary>
    /// The reports take each day's completeness and re-triage from the daily totals, so these are made first. False while
    /// another run is at work: the next look tries again. If they fail, the reports are made without them, as "not known".
    /// </summary>
    private async Task<bool> TotalsReadyAsync(CancellationToken cancel)
    {
        try
        {
            return await totals.FillAsync(cancel) is not null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError("Daily totals before the reports failed: {ExceptionType}", e.GetType().Name);
            return true;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            do
            {
                try
                {
                    var now = time.GetUtcNow();
                    if (IsDue(await maker.LastAsync(stoppingToken), now) && await TotalsReadyAsync(stoppingToken) && await maker.MakeAsync(Today(now), stoppingToken) is { } made)
                    {
                        logger.LogInformation("Reports looked at: {Made} made or revised", made);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // The stored reports stay; the next look tries again. Type only: a database message can quote a value.
                    logger.LogError("Making the reports failed: {ExceptionType}", e.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}
