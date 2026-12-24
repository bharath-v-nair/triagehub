using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Trial.Internal;

/// <summary>
/// Writes <c>trial.site_day_summary</c> for the closed days from the visits themselves, as the system role. It fills every
/// day that has no row, and counts the last <see cref="Again"/> days once more, because an offline tablet can bring a
/// triage days late. A second run changes nothing. It reads other modules' tables with SQL, select only (ADR 0039).
/// </summary>
/// <remarks>A day without arrivals gets no row: more often a server or a hospital that was off than an empty department.</remarks>
internal sealed class DailyTotals(IServiceScopeFactory scopes, TimeProvider time) : IDailyTotals
{
    /// <summary>The closed days that are counted again: as far back as a report is looked at again (ADR 0040), two months before this one.</summary>
    public const int Again = 93;

    /// <summary>The search for older missing days reads every arrival, so each server does it once, at its first run.</summary>
    private volatile bool _searched;

    // Two servers, or a restart during a run: the second one finds the lock taken and leaves.
    private const string TryAlone = "select pg_try_advisory_xact_lock(hashtext('trial.daily_totals'))";

    // A month at a time: each one is stored by itself, so a first run on years of visits can stop and go on.
    private const string OlderMonths = """
        select distinct date_trunc('month', a.arrived_at at time zone 'Asia/Kolkata')::date
          from registration.arrival a
         where not a.is_training and a.arrived_at < $1::date::timestamp at time zone 'Asia/Kolkata'
           and not exists (select 1 from trial.site_day_summary s where s.site_id = a.site_id and s.day = (a.arrived_at at time zone 'Asia/Kolkata')::date)
         order by 1
        """;

    // Days $1 to $2 (not included), the clock $3, counted again from $4.
    // The definitions of the overview's "today": the first triage received, no times for a brought-dead patient (ADR 0027 §9).
    // Complete: the five vital signs of the analysis plan; a brought-dead patient needs none; "not measured" is an answer, as
    // in the study's checks (triage.vitals_complete is stricter). Re-triage: as in the research copy (ReportingCopy); a triage
    // from before the due time was stored counts as nothing due.
    // Every day is judged at 06:00 the next morning, as the reports do (ADR 0040), never by the clock: else normal care after a
    // run would change the day in the next one. Only rows that this job counted are replaced: generated history may keep only a
    // sample of a day's visits.
    private const string Fill = """
        with visit as (
          select a.id, a.site_id, a.arrived_at, a.is_synthetic, l.day,
                 least($3, (l.day + 1)::timestamp at time zone 'Asia/Kolkata' + interval '6 hours') as judged_at
            from registration.arrival a cross join lateral (select (a.arrived_at at time zone 'Asia/Kolkata')::date as day) l
           where not a.is_training and a.arrived_at >= $1::date::timestamp at time zone 'Asia/Kolkata' and a.arrived_at < $2::date::timestamp at time zone 'Asia/Kolkata'
        ), fact as (
          select v.site_id, v.day, v.is_synthetic, d.kind is not distinct from 'brought_dead' as dead,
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
                from triage.triage f where f.site_id = v.site_id and f.arrival_id = v.id and f.seq = 1 and f.clinical_at < v.judged_at) t on true
            left join lateral (
              select count(*) filter (where x.due < x.until)::int as due, count(*) filter (where x.due < x.until and x.next_at <= x.due)::int as on_time
                from (select q.retriage_due_at as due, lead(q.clinical_at) over (order by q.clinical_at, q.seq) as next_at,
                             least(e.at, case when d.kind in ('died_in_ed', 'brought_dead') then d.at end, v.judged_at) as until
                        from triage.triage q where q.site_id = v.site_id and q.arrival_id = v.id) x) r on true
           where s.day is null or (s.is_counted and v.day >= $4)
        ), total as (
          select site_id, day, count(*)::int as arrivals, count(wait)::int as triaged, count(*) filter (where dead or vitals)::int as complete,
                 sum(due)::int as due, sum(on_time)::int as on_time, bool_or(is_synthetic) as is_synthetic
            from fact group by site_id, day
        ), minute as (
          select site_id, day, wait, count(*)::int as n from fact where wait is not null group by site_id, day, wait
        ), histogram as (
          select n.site_id, n.day, array_agg(coalesce(c.n, 0) order by b.wait) as minutes
            from total n cross join generate_series(0, 240) b(wait)
            left join minute c on c.site_id = n.site_id and c.day = n.day and c.wait = b.wait
           group by n.site_id, n.day
        )
        insert into trial.site_day_summary as old (site_id, day, site_mode, arrivals, triaged, complete, retriage_due, retriage_on_time, door_to_triage_minutes, is_synthetic, is_counted, created_at)
        select n.site_id, n.day,
               (select p.planned_mode from trial.site_mode_period p where p.site_id = n.site_id and n.day between p.planned_starts_on and p.planned_ends_on
                 order by p.period_index desc limit 1),
               n.arrivals, n.triaged, n.complete, n.due, n.on_time,
               h.minutes, n.is_synthetic, true, $3
          from total n join histogram h on h.site_id = n.site_id and h.day = n.day
        on conflict (site_id, day) do update
           set site_mode = excluded.site_mode, arrivals = excluded.arrivals, triaged = excluded.triaged, complete = excluded.complete,
               retriage_due = excluded.retriage_due, retriage_on_time = excluded.retriage_on_time,
               door_to_triage_minutes = excluded.door_to_triage_minutes, is_synthetic = excluded.is_synthetic, created_at = excluded.created_at
         where old.is_counted
           and (old.site_mode, old.arrivals, old.triaged, old.complete, old.retriage_due, old.retriage_on_time, old.door_to_triage_minutes)
               is distinct from (excluded.site_mode, excluded.arrivals, excluded.triaged, excluded.complete, excluded.retriage_due, excluded.retriage_on_time, excluded.door_to_triage_minutes)
        """;

    public async Task<int?> FillAsync(CancellationToken cancel)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().ToOffset(NightlyTotals.Ist).DateTime);
        var recent = today.AddDays(-Again);
        if (await FillAsync(recent, today, recent, cancel) is not { } written)
        {
            return null;
        }

        foreach (var month in _searched ? [] : await OlderMonthsAsync(recent, cancel))
        {
            var end = month.AddMonths(1) < recent ? month.AddMonths(1) : recent;
            if (await FillAsync(month, end, recent, cancel) is not { } older)
            {
                return null;
            }

            written += older;
        }

        _searched = true;
        return written;
    }

    private async Task<int?> FillAsync(DateOnly from, DateOnly to, DateOnly again, CancellationToken cancel)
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

        await using var fill = transaction.CreateCommand(Fill, from, to, time.GetUtcNow(), again);
        // Three months of seven large hospitals take longer than the usual 30 s on a busy server.
        fill.CommandTimeout = 300;
        var written = await fill.ExecuteNonQueryAsync(cancel);
        await transaction.CommitAsync(cancel);
        return written;
    }

    private async Task<List<DateOnly>> OlderMonthsAsync(DateOnly before, CancellationToken cancel)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancel);
        List<DateOnly> months = [];
        await using (var command = transaction.CreateCommand(OlderMonths, before))
        {
            command.CommandTimeout = 300;
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                months.Add(reader.GetFieldValue<DateOnly>(0));
            }
        }

        await transaction.CommitAsync(cancel);
        return months;
    }
}

/// <summary>Where the totals are switched off, their readers go on with what is there.</summary>
internal sealed class NoDailyTotals : IDailyTotals
{
    public Task<int?> FillAsync(CancellationToken cancel) => Task.FromResult<int?>(0);
}

/// <summary>
/// Fills the daily totals just after midnight IST (<c>DailyTotals:Enabled=false</c> stops it), so the dashboard and the overview
/// have the day that closed. The day is final at 06:00, when the morning reports fill the totals again before they read them.
/// It looks every five minutes and once at the start, so a server that slept for days catches up when it wakes.
/// </summary>
internal sealed class NightlyTotals(IDailyTotals totals, TimeProvider time, ILogger<NightlyTotals> logger) : BackgroundService
{
    public static readonly TimeSpan Ist = new(5, 30, 0);
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    /// <summary>Due when this server's last run was before the latest 00:05 IST, or it has made none.</summary>
    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now)
    {
        var latest = new DateTimeOffset(now.ToOffset(Ist).Date.AddMinutes(5), Ist);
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
