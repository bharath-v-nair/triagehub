using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>One arrival as the figures need it: times and codes, nothing that identifies a patient or a member of staff.</summary>
internal sealed record Visit(DateTimeOffset ArrivedAt, bool BroughtDead, string? Zone, string? RulesZone, DateTimeOffset? TriagedAt,
    DateTimeOffset? DoctorAt, string? Disposition, DateTimeOffset? EndedAt, bool Lwbs, string? ServerZone = null,
    DateTimeOffset? DecidedAt = null)
{
    /// <summary>The visit as it stood at a moment: what happened later is not known yet.</summary>
    public Visit AsAt(DateTimeOffset moment)
    {
        var (triaged, decided, ended) = (TriagedAt <= moment, DecidedAt <= moment, EndedAt <= moment);
        return this with
        {
            Zone = triaged ? Zone : null,
            RulesZone = triaged ? RulesZone : null,
            ServerZone = triaged ? ServerZone : null,
            TriagedAt = triaged ? TriagedAt : null,
            DoctorAt = DoctorAt <= moment ? DoctorAt : null,
            Disposition = decided ? Disposition : null,
            EndedAt = ended ? EndedAt : null,
            Lwbs = Lwbs && ended,
        };
    }
}

/// <summary>Waits against a target. <see cref="Waiting"/>: not over yet and still inside the target, so neither met nor missed.</summary>
internal sealed record WaitFigure(int Within, int Over, int Waiting, int? MedianMinutes);

internal sealed record ZoneFigure(string Zone, int Arrivals, int TargetMinutes, WaitFigure Doctor);

/// <summary>What happened to the patients who arrived at one site in one period. The dashboard and the reports share it.</summary>
internal sealed record SiteFigures(int Arrivals, int Triaged, int BroughtDead, int Lwbs, WaitFigure Triage, IReadOnlyList<ZoneFigure> Zones,
    IReadOnlyDictionary<string, int> Dispositions)
{
    /// <summary>
    /// Counts by the zone of the first triage. A patient who left before the wait ended counts as over: nobody saw them in
    /// time. Brought dead is not a wait.
    /// </summary>
    public static SiteFigures From(IReadOnlyCollection<Visit> visits, DateTimeOffset now)
    {
        var alive = visits.Where(v => !v.BroughtDead).ToList();
        return new(visits.Count, visits.Count(v => v.TriagedAt is not null), visits.Count(v => v.BroughtDead), visits.Count(v => v.Lwbs),
            Wait(alive.Select(v => (v.ArrivedAt, First(v.TriagedAt, v.DoctorAt), v.EndedAt, Targets.Triage)), now),
            [.. Targets.Zones.Select(zone =>
            {
                var inZone = alive.Where(v => v.Zone == zone).ToList();
                return new ZoneFigure(zone, inZone.Count, Targets.Doctor(zone)!.Value,
                    Wait(inZone.Select(v => (v.ArrivedAt, v.DoctorAt, v.EndedAt, Targets.Doctor(Targets.Measured(v.Zone, v.RulesZone, v.ServerZone))!.Value)), now));
            })],
            visits.Where(v => v.Disposition is not null).GroupBy(v => v.Disposition!).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()));
    }

    // A doctor who sees the patient before any triage ends the wait for triage, as on the board.
    private static DateTimeOffset? First(DateTimeOffset? a, DateTimeOffset? b) => a < b || b is null ? a : b;

    private static WaitFigure Wait(IEnumerable<(DateTimeOffset From, DateTimeOffset? Done, DateTimeOffset? Ended, int Target)> waits, DateTimeOffset now)
    {
        int within = 0, over = 0, waiting = 0;
        List<int> done = [];
        foreach (var (from, at, ended, target) in waits)
        {
            if (at is { } reached)
            {
                var minutes = Targets.Minutes(from, reached);
                done.Add(minutes);
                _ = minutes <= target ? within++ : over++;
            }
            else
            {
                _ = ended is null && Targets.Minutes(from, now) <= target ? waiting++ : over++;
            }
        }

        return new(within, over, waiting, Targets.Median(done));
    }
}

/// <summary>
/// The reads behind the figures. They cross modules with SQL, select only (ADR 0039), in the caller's request or system
/// transaction; row-level security still limits an application role to its own site.
/// </summary>
internal static class FiguresQuery
{
    // LWBS as the glossary counts it: confirmed after a hall check, or absconded without a doctor contact (ADR 0026). The first
    // triage by clinical time, not by receipt: an offline tablet's first triage can arrive after a re-triage. The desk's
    // brought-dead flag counts until a triage or a doctor's decision says otherwise (ADR 0027 §9).
    // A Red lowered without a doctor stays Red, as on the board (ADR 0023 §5).
    private const string VisitRows = """
        select a.arrived_at, case when d.kind is not null then d.kind = 'brought_dead' else coalesce(a.brought_dead_flag, false) and t.clinical_at is null end,
               t.confirmed_zone, t.suggested_zone, t.clinical_at, s.first_doctor_at, d.kind, coalesce(e.at, d.at),
               coalesce(e.kind = 'lwbs', false) or coalesce(d.kind = 'absconded' and s.first_doctor_at is null, false), t.server_zone, d.at
          from registration.arrival a
          left join lateral (select case when 'red_lowered_without_doctor' = any(f.validation_flags) then 'red' else f.confirmed_zone end as confirmed_zone, f.suggested_zone, f.server_zone, f.clinical_at from triage.triage f
                              where f.site_id = a.site_id and f.arrival_id = a.id order by f.clinical_at, f.seq limit 1) t on true
          left join triage.arrival_state s on s.arrival_id = a.id
          left join triage.disposition d on d.arrival_id = a.id
          left join triage.ed_exit e on e.arrival_id = a.id
         where a.site_id = $1 and a.arrived_at >= $2 and a.arrived_at < $3 and not a.is_training
        """;

    public static async Task<IReadOnlyList<Visit>> VisitsAsync(RequestTransaction transaction, Guid siteId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand(VisitRows, siteId, from.ToUniversalTime(), to.ToUniversalTime());
        await using var reader = await command.ExecuteReaderAsync(cancel);
        List<Visit> visits = [];
        while (await reader.ReadAsync(cancel))
        {
            visits.Add(new(reader.GetFieldValue<DateTimeOffset>(0), reader.GetBoolean(1), Text(2), Text(3), Time(4), Time(5), Text(6), Time(7), reader.GetBoolean(8), Text(9), Time(10)));
        }

        return visits;

        string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        DateTimeOffset? Time(int i) => reader.IsDBNull(i) ? null : reader.GetFieldValue<DateTimeOffset>(i);
    }
}
