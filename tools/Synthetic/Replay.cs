using System.Text;
using Npgsql;

namespace TriageHub.Synthetic;

/// <param name="Arrival">The arrival as it stands right after this event.</param>
public sealed record ReplayEvent(DateTimeOffset At, string Kind, SyntheticArrival Arrival)
{
    /// <summary>The doctor the derived state names after this event.</summary>
    public Guid? ResponsibleDoctor => Arrival.ResponsibleDoctorAt(At);
}

/// <summary>
/// Replay (ADR 0008, review S22): streams a freshly generated stretch of one site's day into the live database, sped up,
/// with the outbox events the API would raise so boards and displays update live. It runs for one visitor session (a
/// bounded number of minutes, or until stopped), never around the clock, so a hosted database can sleep in between.
/// </summary>
public static class Replay
{
    public const int MaxMinutes = 120;

    /// <summary>Share of re-triages the nurse does late, and how late (minutes); the rest are done in the 4 minutes before due.</summary>
    public const double LateShare = 0.2;

    public const int LateMin = 2;

    public const int LateMax = 12;

    /// <inheritdoc cref="Events(SyntheticArrival, DateTimeOffset?)"/>
    public static IEnumerable<ReplayEvent> Events(SyntheticArrival a) => Events(a, null);

    /// <summary>
    /// An arrival's events in order: register, triage, re-triages, seen, handovers, close. Each event carries the latest triage at
    /// its moment, so the derived state (next re-triage due, latest triage) never steps back to an older one. A patient still in
    /// treatment at a shift change is handed to the incoming shift (a "handover", up to the close, or to
    /// <paramref name="openUntil"/> for a stay still open then).
    /// </summary>
    public static IEnumerable<ReplayEvent> Events(SyntheticArrival a, DateTimeOffset? openUntil)
    {
        yield return new(a.ArrivedAt, "register", a with { Triage = null, FirstDoctorAt = null, Disposition = null });
        if (a.Triage is not { } t)
        {
            if (a.FirstDoctorAt is { } early && !a.BroughtDead)
            {
                yield return new(early, "seen", a with { Disposition = null });
                foreach (var change in Doctors.ChangesBetween(early, a.Disposition?.At ?? openUntil ?? early))
                {
                    yield return new(change, "handover", a with { Disposition = null });
                }
            }

            if (a.Disposition is { } closed)
            {
                yield return new(closed.At, "close", a);
            }

            yield break;
        }

        var triages = Retriages(a, openUntil).Prepend(t).ToList();
        SyntheticTriage Latest(DateTimeOffset at) => triages.Last(x => x.Seq == 1 || x.PerformedAt <= at);

        yield return new(t.ReceivedAt, "triage", a with { FirstDoctorAt = null, Disposition = null });

        // Re-triages and the doctor's first look interleave by time; close is always last (a late entry keeps the order).
        var middle = new List<ReplayEvent>();
        foreach (var r in triages.Skip(1))
        {
            var seenBy = a.FirstDoctorAt is { } s && s <= r.PerformedAt ? a.FirstDoctorAt : null;
            // Never before the first triage reached the server (an offline triage can arrive late).
            middle.Add(new(r.ReceivedAt > t.ReceivedAt ? r.ReceivedAt : t.ReceivedAt, "retriage", a with { Triage = r, FirstDoctorAt = seenBy, Disposition = null }));
        }

        if (a.FirstDoctorAt is { } seen && !a.BroughtDead)
        {
            middle.Add(new(seen, "seen", a with { Triage = Latest(seen), Disposition = null }));
            foreach (var change in Doctors.ChangesBetween(seen, a.Disposition?.At ?? openUntil ?? seen))
            {
                middle.Add(new(change, "handover", a with { Triage = Latest(change), Disposition = null }));
            }
        }

        foreach (var e in middle.OrderBy(e => e.At))
        {
            yield return e;
        }

        if (a.Disposition is { } d)
        {
            yield return new(d.At, "close", a with { Triage = Latest(d.At) });
        }
    }

    /// <summary>
    /// The re-triages of a stay up to its end (the disposition), or up to <paramref name="openUntil"/> for a stay still open
    /// then: every 15 minutes for Red and Yellow, 60 for Green, mostly just before due and sometimes a few minutes late, so a
    /// board shows only the odd overdue patient. The same answers as the first triage; ids and times come from the arrival id,
    /// so a re-run writes nothing twice. An open stay with no <paramref name="openUntil"/> gets none: how long it lasts is not
    /// known yet.
    /// </summary>
    public static IEnumerable<SyntheticTriage> Retriages(SyntheticArrival a, DateTimeOffset? openUntil = null, double lateShare = LateShare)
    {
        if (a.Triage is not { } first || (a.Disposition?.At ?? openUntil) is not { } end)
        {
            yield break;
        }

        var rng = Rng.For(0, $"retriage:{a.Id}");
        var interval = TimeSpan.FromMinutes(first.Confirmed == "green" ? 60 : 15);
        var last = first.PerformedAt;
        for (var seq = 2; ; seq++)
        {
            var due = last + interval;
            var at = rng.Chance(lateShare) ? due.AddMinutes(rng.Between(LateMin, LateMax)) : due.AddMinutes(-rng.Between(0, 4));
            at = at > last ? at : last.AddMinutes(1);
            if (at >= end)
            {
                yield break;
            }

            // A clean entry: the first triage's planted errors stay on it alone (the manifest lists them once), and an override
            // carries its reason so no re-triage is a reasonless override.
            yield return first with
            {
                Id = DerivedId(a.Id, seq),
                PerformedAt = at,
                ReceivedAt = at,
                Offline = false,
                Flags = [],
                Seq = seq,
                OverrideReason = first.Suggested == first.Confirmed || first.OverrideReasonCode is not null ? null
                    : first.OverrideReason ?? "Same findings as the first triage",
            };
            last = at;
        }
    }

    private static Guid DerivedId(Guid arrival, int seq)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{arrival}:retriage:{seq}"));
        hash[6] = (byte)(0x70 | (hash[6] & 0x0F));
        hash[8] = (byte)(0x80 | (hash[8] & 0x3F));
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    /// <summary>The session's events in wall-clock order: <paramref name="minutes"/> × <paramref name="speed"/> simulated minutes from now.</summary>
    public static IReadOnlyList<ReplayEvent> Plan(Parameters parameters, int site, ulong seed, DateTimeOffset start, double speed, int minutes)
    {
        var simulated = TimeSpan.FromMinutes(minutes * speed);
        var profile = new Profile("replay", null, (int)Math.Ceiling(simulated.TotalHours), 1.0, null, site);
        var generator = new Generator(parameters, new VitalsPool(seed), seed);
        var simEnd = start + TimeSpan.FromHours(profile.Hours!.Value);
        var simStart = Generator.Window(profile, simEnd).From;
        var end = start.AddMinutes(minutes);
        return [.. generator.Arrivals(profile, simEnd)
            .Where(a => a.SiteNo == site)
            .Select(a => a.Map(t => start + (t - simStart) / speed))
            .SelectMany(Events)
            .Where(e => e.At <= end)
            .OrderBy(e => e.At)];
    }

    public static async Task RunAsync(IReadOnlyList<ReplayEvent> events, string connectionString, TimeProvider time, CancellationToken cancel)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancel);
        await using (var doctors = new NpgsqlCommand(Doctors.StaffSql(), connection))
        {
            await doctors.ExecuteNonQueryAsync(cancel);
        }

        foreach (var e in events)
        {
            var wait = e.At - time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, time, cancel);
            }

            var sql = new StringBuilder(SqlWriter.Begin);
            SqlWriter.Event(sql, e);
            await using var command = new NpgsqlCommand(sql.Append(SqlWriter.Commit).ToString(), connection);
            await command.ExecuteNonQueryAsync(cancel);
        }
    }
}
