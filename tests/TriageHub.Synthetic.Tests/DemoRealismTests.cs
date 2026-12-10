using TriageHub.Synthetic;

namespace TriageHub.Synthetic.Tests;

/// <summary>The live demo looks like a working ED: a named doctor with each patient seen, and re-triages done on time for most
/// patients so only the odd one shows overdue.</summary>
public class DemoRealismTests
{
    private static readonly DateTimeOffset Hour = new(2026, 11, 10, 9, 0, 0, Generator.Ist);

    private static readonly VitalsPool Pool = new(Outputs.DefaultSeed, entriesPerCategory: 2);

    private static readonly Lazy<IReadOnlyList<ReplayEvent>> Day = new(() =>
        [.. Enumerable.Range(-12, 15).SelectMany(h => LiveFeed.HourEvents(Parameters.Load(), Pool, Outputs.DefaultSeed, Hour.AddHours(h)))]);

    [Fact]
    public void Every_doctor_has_a_distinct_name_with_the_Dr_prefix()
    {
        var names = Enumerable.Range(1, 7)
            .SelectMany(site => Enumerable.Range(0, 3).SelectMany(shift => Enumerable.Range(0, Doctors.PerShift).Select(k => Doctors.Name(site, shift, k))))
            .ToList();

        Assert.Equal(7 * 3 * Doctors.PerShift, names.Distinct().Count());
        Assert.All(names, n => Assert.StartsWith("Dr. ", n, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(7, 59, 2)]
    [InlineData(8, 0, 0)]
    [InlineData(13, 59, 0)]
    [InlineData(14, 0, 1)]
    [InlineData(20, 0, 2)]
    [InlineData(23, 30, 2)]
    public void Shifts_run_8_to_14_14_to_20_and_20_to_8_IST(int hour, int minute, int shift)
    {
        var at = new DateTimeOffset(2026, 11, 10, hour, minute, 0, Generator.Ist);

        var (found, start) = Doctors.ShiftAt(at);

        Assert.Equal(shift, found);
        Assert.InRange(at - start, TimeSpan.Zero, Doctors.Length(found));
    }

    [Fact]
    public void A_patient_seen_by_a_doctor_is_with_one_of_that_sites_doctors_on_shift_then()
    {
        var seen = Day.Value.Where(e => e.Kind == "seen").ToList();

        Assert.NotEmpty(seen);
        Assert.All(seen, e =>
        {
            var doctor = Doctors.For(e.Arrival.SiteNo, e.At, e.Arrival.Id);
            var (shift, _) = Doctors.ShiftAt(e.At);
            Assert.Contains(doctor, Enumerable.Range(0, Doctors.PerShift).Select(k => Doctors.Id(e.Arrival.SiteNo, shift, k)));
        });
        // Patients spread over the shift's doctors.
        Assert.True(seen.Select(e => Doctors.For(e.Arrival.SiteNo, e.At, e.Arrival.Id)).Distinct().Count() > 7 * 2);
    }

    [Fact]
    public void Re_triages_follow_the_zone_interval_until_the_stay_ends_with_their_own_ids()
    {
        var retriages = Day.Value.Where(e => e.Kind == "retriage").ToList();

        Assert.NotEmpty(retriages);
        Assert.Equal(retriages.Count, retriages.Select(e => e.Arrival.Triage!.Id).Distinct().Count());
        Assert.All(Day.Value.Where(e => e.Kind == "close" && e.Arrival.Triage is not null).Select(e => e.Arrival), a =>
        {
            var list = Replay.Retriages(a).ToList();
            var interval = TimeSpan.FromMinutes(a.Triage!.Confirmed == "green" ? 60 : 15);
            var previous = a.Triage!.PerformedAt;
            for (var i = 0; i < list.Count; i++)
            {
                // Clean entries: planted errors stay on the first triage, and an override always has its reason.
                Assert.Empty(list[i].Flags);
                Assert.True(list[i].Suggested == list[i].Confirmed || list[i].OverrideReason is not null || list[i].OverrideReasonCode is not null);
                Assert.Equal(i + 2, list[i].Seq);
                Assert.InRange(list[i].PerformedAt, previous, previous + interval + TimeSpan.FromMinutes(Replay.LateMax));
                previous = list[i].PerformedAt;
            }

            Assert.True(previous < a.Disposition!.At);
        });
    }

    [Fact]
    public void A_stay_still_open_when_loaded_has_its_re_triages_up_to_then_so_it_is_at_most_a_little_late()
    {
        // The demo load (SqlWriter, asOf = now) cuts stays still open then: their re-triages so far are done, as on a working
        // board, not none (which showed every open Red and Yellow patient hours overdue).
        var open = Day.Value.GroupBy(e => e.Arrival.Id)
            .Where(g => g.Any(e => e.Kind == "triage") && g.Any(e => e.Kind == "close"))
            .Select(g => (Arrival: g.First(e => e.Kind == "triage").Arrival, AsOf: g.First(e => e.Kind == "close").At))
            .Where(x => x.AsOf - x.Arrival.Triage!.PerformedAt > TimeSpan.FromMinutes(90))
            .ToList();

        Assert.NotEmpty(open);
        Assert.All(open, x =>
        {
            var last = Replay.Events(x.Arrival, x.AsOf).Last(e => e.At <= x.AsOf).Arrival;
            Assert.True(last.Triage!.Seq > 1, "re-triages before the load time");
            Assert.True(last.NextRetriageDueAt >= x.AsOf.AddMinutes(-Replay.LateMax), $"due {last.NextRetriageDueAt} at {x.AsOf}");
        });
    }

    [Fact]
    public void An_arrivals_state_never_steps_back_to_an_older_triage()
    {
        Assert.All(Day.Value.GroupBy(e => e.Arrival.Id), arrival =>
        {
            var seqs = arrival.Where(e => e.Arrival.Triage is not null).Select(e => e.Arrival.Triage!.Seq).ToList();
            Assert.Equal(seqs.Order(), seqs);
        });
    }

    [Fact]
    public void Only_one_or_two_patients_per_site_are_overdue_for_re_triage_at_a_time()
    {
        var byArrival = Day.Value.GroupBy(e => e.Arrival.Id).Select(g => g.ToList()).ToList();
        var samples = Enumerable.Range(0, 24).Select(i => Hour.AddMinutes(i * 5)).ToList();

        var overduePerSite = samples.Select(now =>
        {
            var overdue = byArrival
                .Select(events => events.LastOrDefault(e => e.At <= now))
                .Where(e => e is not null && e.Kind != "close" && e.Arrival.NextRetriageDueAt <= now)
                .Count();
            return overdue / 7.0;
        }).ToList();

        Assert.InRange(overduePerSite.Average(), 0.2, 2.0);
        Assert.All(overduePerSite, n => Assert.True(n <= 3, $"{n:0.0} overdue per site"));
    }
}
