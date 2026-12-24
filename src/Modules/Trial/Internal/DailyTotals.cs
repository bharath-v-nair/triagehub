using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Trial.Internal;

/// <summary>
/// Writes <c>trial.site_day_summary</c> for the closed days from the visits themselves, as the system role. It fills every
/// day that has no row, and counts the last <see cref="Again"/> days once more, because an offline tablet can bring a
/// triage days late. A second run changes nothing. It reads other modules' tables with SQL, select only (ADR 0039).
/// </summary>
/// <remarks>A day without arrivals gets no row: more often a server or a hospital that was off than an empty department.</remarks>
internal sealed class DailyTotals(IServiceScopeFactory scopes, TimeProvider time)
{
    /// <summary>The closed days that are counted again each night.</summary>
    public const int Again = 7;

    // Two servers, or a restart during a run: the second one finds the lock taken and leaves.
    private const string TryAlone = "select pg_try_advisory_xact_lock(hashtext('trial.daily_totals'))";

    // The definitions of the overview's "today", so a day keeps its figures when it closes: the first triage received, no times
    // for a brought-dead patient (ADR 0027 §9). Complete: the five vital signs of the analysis plan; a brought-dead patient
    // needs none. Re-triage: as in the research copy (ReportingCopy); a triage from before the due time was stored counts as
    // nothing due. Generated history (is_synthetic) is never replaced: its days keep only a sample of their visits.
    private const string Fill = """
        with visit as (
          select a.id, a.site_id, a.arrived_at, (a.arrived_at at time zone 'Asia/Kolkata')::date as day
            from registration.arrival a
           where not a.is_training and a.arrived_at < $1::date::timestamp at time zone 'Asia/Kolkata'
        ), fact as (
          select v.site_id, v.day, d.kind is not distinct from 'brought_dead' as dead,
                 -- Not yet triaged is no wait: least and greatest would make a missing time 0 minutes.
                 case when d.kind is distinct from 'brought_dead' and t.clinical_at is not null then
                   least(240, greatest(0, floor(extract(epoch from t.clinical_at - v.arrived_at) / 60)))::int end as wait,
                 coalesce(t.vitals, false) as vitals, coalesce(r.due, 0) as due, coalesce(r.on_time, 0) as on_time
            from visit v
            left join trial.site_day_summary s on s.site_id = v.site_id and s.day = v.day
            left join triage.disposition d on d.arrival_id = v.id
            left join triage.ed_exit e on e.arrival_id = v.id
            left join lateral (
              select f.clinical_at,
                     (select bool_and(coalesce(jsonb_typeof(f.inputs -> k) = 'number' or (k = 'temperatureC' and f.inputs -> 'temperatureNotMeasured' = 'true'::jsonb), false))
                        from unnest(array['respiratoryRate', 'spo2', 'heartRate', 'systolicBp', 'temperatureC']) k) as vitals
                from triage.triage f where f.site_id = v.site_id and f.arrival_id = v.id and f.seq = 1) t on true
            left join lateral (
              select count(*) filter (where x.due < x.until)::int as due, count(*) filter (where x.due < x.until and x.next_at <= x.due)::int as on_time
                from (select q.retriage_due_at as due, lead(q.clinical_at) over (order by q.clinical_at, q.seq) as next_at,
                             least(e.at, case when d.kind in ('died_in_ed', 'brought_dead') then d.at end, $2) as until
                        from triage.triage q where q.site_id = v.site_id and q.arrival_id = v.id) x) r on true
           where s.day is null or (not s.is_synthetic and v.day >= $1::date - $3::int)
        ), total as (
          select site_id, day, count(*)::int as arrivals, count(wait)::int as triaged, count(*) filter (where dead or vitals)::int as complete,
                 sum(due)::int as due, sum(on_time)::int as on_time
            from fact group by site_id, day
        ), minute as (
          select site_id, day, wait, count(*)::int as n from fact where wait is not null group by site_id, day, wait
        ), histogram as (
          select n.site_id, n.day, array_agg(coalesce(c.n, 0) order by b.wait) as minutes
            from total n cross join generate_series(0, 240) b(wait)
            left join minute c on c.site_id = n.site_id and c.day = n.day and c.wait = b.wait
           group by n.site_id, n.day
        )
        insert into trial.site_day_summary as old (site_id, day, site_mode, arrivals, triaged, complete, retriage_due, retriage_on_time, door_to_triage_minutes, is_synthetic, created_at)
        select n.site_id, n.day,
               coalesce((select p.planned_mode from trial.site_mode_period p where p.site_id = n.site_id and n.day between p.planned_starts_on and p.planned_ends_on
                          order by p.period_index desc limit 1), 'triagehub'),
               n.arrivals, n.triaged, n.complete, n.due, n.on_time,
               h.minutes, false, $2
          from total n join histogram h on h.site_id = n.site_id and h.day = n.day
        on conflict (site_id, day) do update
           set site_mode = excluded.site_mode, arrivals = excluded.arrivals, triaged = excluded.triaged, complete = excluded.complete,
               retriage_due = excluded.retriage_due, retriage_on_time = excluded.retriage_on_time,
               door_to_triage_minutes = excluded.door_to_triage_minutes, created_at = excluded.created_at
         where not old.is_synthetic
           and (old.site_mode, old.arrivals, old.triaged, old.complete, old.retriage_due, old.retriage_on_time, old.door_to_triage_minutes)
               is distinct from (excluded.site_mode, excluded.arrivals, excluded.triaged, excluded.complete, excluded.retriage_due, excluded.retriage_on_time, excluded.door_to_triage_minutes)
        """;

    /// <summary>Returns how many days it wrote or corrected; null when another run is at work.</summary>
    public async Task<int?> FillAsync(CancellationToken cancel)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancel);
        await using (var alone = transaction.CreateCommand(TryAlone))
        {
            if (await alone.ExecuteScalarAsync(cancel) is not true)
            {
                return null;
            }
        }

        var now = time.GetUtcNow();
        await using var fill = transaction.CreateCommand(Fill, DateOnly.FromDateTime(now.ToOffset(NightlyTotals.Ist).DateTime), now, Again);
        // The first run on a database with years of visits takes longer than the usual 30 s.
        fill.CommandTimeout = 300;
        var written = await fill.ExecuteNonQueryAsync(cancel);
        await transaction.CommitAsync(cancel);
        return written;
    }
}

/// <summary>
/// Fills the daily totals once a night, at 01:00 IST (<c>DailyTotals:Enabled=false</c> stops it): before the research copy
/// (02:00) and the morning reports (06:00). It looks every five minutes and once at the start, so a server that slept for
/// days catches up when it wakes.
/// </summary>
internal sealed class NightlyTotals(DailyTotals totals, TimeProvider time, ILogger<NightlyTotals> logger) : BackgroundService
{
    public static readonly TimeSpan Ist = new(5, 30, 0);
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    /// <summary>Due when this server's last run was before the latest 01:00 IST, or it has made none.</summary>
    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now)
    {
        var latest = new DateTimeOffset(now.ToOffset(Ist).Date.AddHours(1), Ist);
        latest = latest > now ? latest.AddDays(-1) : latest;
        return last is not { } at || at < latest;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Kept in memory only: a restart runs once more, and a run without news writes nothing.
        DateTimeOffset? last = null;
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            do
            {
                try
                {
                    var now = time.GetUtcNow();
                    if (IsDue(last, now) && await totals.FillAsync(stoppingToken) is { } days)
                    {
                        last = now;
                        logger.LogInformation("Daily totals: {Days} days written or corrected", days);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Nothing was written; the next look tries again. Type only: a database message can quote a value.
                    logger.LogError("Daily totals failed: {ExceptionType}", e.GetType().Name);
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
