using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TriageHub.Synthetic;

namespace TriageHub.Synthetic.Tests;

/// <summary>
/// Simulated pilot B (ADR 0030): the dataset tells the chapter 1 story. Each weekly number of the chapter 1 dashboard is
/// measured from the generated rows and must be within ±10% (relative) of the page.
/// </summary>
public class PilotBTests
{
    private static readonly Parameters Real = Parameters.Load();

    private static readonly Lazy<PilotBData> Data = new(() => new PilotB(Real, Outputs.DefaultSeed).Generate());

    private static SyntheticArrival[] Arrivals => Data.Value.Arrivals;

    // Chapter 1 § 2, weeks 9-12.
    private static readonly int[] ArrivalsByWeek = [2760, 2910, 2840, 2795];
    private static readonly double[] Coverage = [0.55, 0.70, 0.79, 0.84];
    private static readonly double[] Completeness = [0.96, 0.97, 0.97, 0.96];
    private static readonly double[] TriageMinutes = [5.6, 5.0, 4.7, 4.6];
    private static readonly double[] Duplicates = [0.041, 0.036, 0.030, 0.028];
    private static readonly int[] RangeWarnings = [212, 188, 150, 141];

    private static void Near(double expected, double? actual, string what) =>
        Assert.True(actual is { } a && Math.Abs(a - expected) <= 0.1 * expected, $"{what}: expected {expected} ±10%, got {actual}");

    [Fact]
    public void Each_chapter_1_weekly_number_is_within_10_percent()
    {
        for (var i = 0; i < 4; i++)
        {
            var week = PilotWeekly.Measure(Arrivals, Data.Value.Incidents, Real, 9 + i, 9 + i);
            Near(ArrivalsByWeek[i], week.Arrivals, $"wk {9 + i} arrivals");
            Near(Coverage[i], week.Coverage, $"wk {9 + i} coverage");
            Near(Completeness[i], week.Completeness, $"wk {9 + i} completeness");
            Near(TriageMinutes[i], week.MedianTriageMinutes, $"wk {9 + i} median triage time");
            Near(Duplicates[i], week.DuplicateShare, $"wk {9 + i} duplicates");
            Near(RangeWarnings[i], week.RangeWarnings, $"wk {9 + i} range warnings");
        }

        Near(0.61, PilotWeekly.Measure(Arrivals, Data.Value.Incidents, Real, 12, 12).NightCoverage, "wk 12 night coverage");
        var paper = PilotWeekly.Measure(Arrivals, Data.Value.Incidents, Real, 5, 8);
        Near(2800, paper.Arrivals / 4.0, "paper arrivals per week");
        Near(0.48, paper.Completeness, "paper completeness");
        Near(4.5, paper.MedianTriageMinutes, "paper median triage time");
        Assert.Null(paper.Coverage);
    }

    [Fact]
    public void Outages_fall_on_their_dates_one_in_each_app_week()
    {
        // Chapter 1 dates the Wi-Fi outage Thu 1 Oct (week 9) and the power cut Thu 22 Oct (week 12); the dashboard row reads
        // 0/1/1/1, which the 1 Oct date contradicts. The dates win (ADR 0030): one outage in each of weeks 9-12.
        var outages = Enumerable.Range(9, 4).Select(w => PilotWeekly.Measure(Arrivals, Data.Value.Incidents, Real, w, w).Outages);
        Assert.Equal([1, 1, 1, 1], outages);
        Assert.Equal(0, PilotWeekly.Measure(Arrivals, Data.Value.Incidents, Real, 5, 8).Outages);
    }

    [Fact]
    public void Every_day_has_350_to_500_arrivals_with_a_morning_peak()
    {
        var real = Arrivals.Where(a => !a.Flags.Contains(PilotB.DuplicateFlag)).ToArray();
        var days = real.GroupBy(a => a.TokenDay).ToArray();
        Assert.Equal(new DateOnly(2026, 8, 3), days.Min(d => d.Key));
        Assert.Equal(new DateOnly(2026, 10, 30), days.Max(d => d.Key));
        Assert.Equal(89, days.Length);
        Assert.All(days, d => Assert.InRange(d.Count(), 350, 500));
        var byHour = real.GroupBy(a => a.ArrivedAt.ToOffset(Generator.Ist).Hour).ToDictionary(g => g.Key, g => g.Count());
        Assert.InRange(byHour.MaxBy(h => h.Value).Key, 8, 11);
        Assert.True(byHour[10] > 3 * byHour[3], "the morning peak is well above the small hours");
        Assert.All(real, a => Assert.Equal(1, a.SiteNo));
    }

    [Fact]
    public void Same_seed_gives_the_same_dataset_and_another_seed_does_not()
    {
        static string Hash(PilotBData d) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(d))));

        Assert.Equal(Hash(Data.Value), Hash(new PilotB(Real, Outputs.DefaultSeed).Generate()));
        Assert.NotEqual(Hash(Data.Value), Hash(new PilotB(Real, Outputs.DefaultSeed + 1).Generate()));
    }

    [Fact]
    public void Paper_weeks_are_keyed_in_later_and_app_triages_happen_only_in_live_shifts()
    {
        foreach (var a in Arrivals.Where(a => a.Triage is not null))
        {
            var week = PilotB.Week(a.TokenDay);
            var t = a.Triage!;
            if (t.Flags.Contains(PilotB.PaperFlag))
            {
                Assert.InRange(week, 5, 8);
                Assert.Equal("control", a.SiteMode);
                Assert.True(t.ReceivedAt - t.PerformedAt > TimeSpan.FromHours(12), "paper forms are keyed in later");
            }
            else
            {
                Assert.InRange(week, 9, 13);
                Assert.Equal("triagehub", a.SiteMode);
                Assert.True(PilotB.Live(Real, a.ArrivedAt), $"app triage outside a live shift at {a.ArrivedAt}");
            }
        }

        Assert.DoesNotContain(Arrivals, a => PilotB.Week(a.TokenDay) <= 4 && a.Triage is not null);
        // Respiratory rate is the vital most often blank on paper.
        var paper = Arrivals.Select(a => a.Triage).Where(t => t?.Flags.Contains(PilotB.PaperFlag) == true).Select(t => JsonNode.Parse(t!.Inputs)!.AsObject()).ToArray();
        var missing = PilotB.Vitals.ToDictionary(v => v, v => paper.Count(i => i[v] is null));
        Assert.Equal("respiratoryRate", missing.MaxBy(m => m.Value).Key);
    }

    [Fact]
    public void Stored_results_match_the_rules_and_missing_vitals_never_give_green()
    {
        // The rule engine runs JavaScript (a few ms a call): a seeded sample of 1 in 20, plus every sync-conflict version.
        var triages = Arrivals.Select(a => a.Triage).OfType<SyntheticTriage>().ToArray();
        foreach (var t in triages.Where((_, i) => i % 20 == 0).Concat(Arrivals.SelectMany(a => a.SupersededTriages)))
        {
            var result = VitalsPool.RuleEvaluator.Evaluate(VitalsPool.RuleVersionJson, t.Inputs);
            Assert.Equal(result.Suggestion, t.Suggested);
        }

        foreach (var t in triages)
        {
            var inputs = JsonNode.Parse(t.Inputs)!.AsObject();
            if (PilotB.Vitals.Where(v => v != "temperatureC").Any(v => inputs[v] is null))
            {
                Assert.NotEqual("green", t.Suggested);
            }

            // ADR 0023: a zone below the suggestion ("incomplete" counts as Yellow) always carries a reason code.
            if (PilotB.Rank(t.Confirmed) < PilotB.Rank(t.Suggested))
            {
                Assert.NotNull(t.OverrideReasonCode);
                Assert.Contains(PilotB.ReasonMissingFlag, t.Flags);
                Assert.True(t.Suggested != "red" || t.Flags.Contains(PilotB.RedLoweredFlag));
            }
        }
    }

    [Fact]
    public void The_wifi_outage_queues_23_tablet_records_and_one_conflict_keeps_the_more_urgent_zone()
    {
        var (from, to) = (At(10, 1, 11, 20), At(10, 1, 13, 25));
        var queued = Arrivals.Where(a => a.Triage is { Offline: true } t && t.PerformedAt >= from && t.PerformedAt < to).ToArray();
        Assert.Equal(23, queued.Length);
        Assert.All(queued, a => Assert.True(a.Triage!.ReceivedAt >= to));
        var conflict = Assert.Single(Arrivals, a => a.Triage?.Flags.Contains(PilotB.ConflictFlag) == true);
        var earlier = Assert.Single(conflict.SupersededTriages);
        Assert.Equal(Urgency(conflict.Triage!.Confirmed), Math.Max(Urgency(conflict.Triage.Confirmed), Urgency(earlier.Confirmed)));
        Assert.NotEqual(earlier.Confirmed, conflict.Triage.Confirmed);
        Assert.Contains(Data.Value.Incidents, i => i.Kind == "wifi_outage" && i.From == from && i.To == to);
    }

    [Fact]
    public void The_power_cut_queues_tablet_records_and_loses_one_desk_draft()
    {
        var (from, to) = (At(10, 22, 15, 40), At(10, 22, 15, 54));
        var cut = Assert.Single(Data.Value.Incidents, i => i.Kind == "power_cut");
        Assert.Equal((from, to), (cut.From, cut.To));
        Assert.All(Arrivals.Where(a => a.Triage is { } t && t.PerformedAt >= from && t.PerformedAt < to), a => Assert.True(a.Triage!.Offline));
        var redone = Assert.Single(cut.ArrivalIds);
        Assert.True(Arrivals.Single(a => a.Id == redone).Triage!.PerformedAt >= to, "the lost draft is entered again after power returns");
    }

    [Fact]
    public void The_night_backfill_has_31_late_records_kept_out_of_the_timing_measure()
    {
        var backfill = Arrivals.Where(a => a.Triage?.Flags.Contains(PilotB.LateFlag) == true && a.Triage.PerformedAt.ToOffset(Generator.Ist).Date == new DateTime(2026, 10, 21)
            && a.ArrivedAt >= At(10, 21, 2, 0) && a.ArrivedAt < At(10, 21, 6, 0)).ToArray();
        Assert.Equal(31, backfill.Length);
        Assert.All(backfill, a =>
        {
            Assert.InRange(a.Triage!.PerformedAt, At(10, 21, 6, 0), At(10, 21, 7, 0));
            Assert.False(string.IsNullOrWhiteSpace(a.Triage.Remark));
        });
        // Later late entries carry the real "Triaged at" time, set back, with the reason.
        Assert.Contains(Arrivals, a => a.Triage is { } t && t.Flags.Contains(PilotB.LateFlag) && t.ClinicalAt < t.PerformedAt && t.Remark is not null);
    }

    [Fact]
    public void Chapter_1_incidents_are_in_the_data_on_their_dates()
    {
        var kinds = Data.Value.Incidents.Select(i => (i.Kind, Day: DateOnly.FromDateTime(i.From.ToOffset(Generator.Ist).DateTime))).ToArray();
        Assert.Contains(("shared_pin", new DateOnly(2026, 9, 28)), kinds);
        Assert.Contains(("unknown_duplicate", new DateOnly(2026, 10, 6)), kinds);
        Assert.Contains(("range_warning", new DateOnly(2026, 10, 9)), kinds);

        // Shared PIN: one nurse's id triages a Red and a Green patient within the same minute.
        var pin = Data.Value.Incidents.Single(i => i.Kind == "shared_pin");
        var pair = Arrivals.Where(a => pin.ArrivalIds.Contains(a.Id)).Select(a => a.Triage!).ToArray();
        Assert.Single(pair.Select(t => t.TriagedBy).Distinct());
        Assert.Equal(["green", "red"], pair.Select(t => t.Confirmed).Order());
        Assert.True((pair.Max(t => t.PerformedAt) - pair.Min(t => t.PerformedAt)) < TimeSpan.FromSeconds(60));

        // Unknown patient, two records: the second (named) record is flagged as a possible duplicate of the first.
        var dup = Data.Value.Incidents.Single(i => i.Kind == "unknown_duplicate");
        var records = Arrivals.Where(a => dup.ArrivalIds.Contains(a.Id)).OrderBy(a => a.ArrivedAt).ToArray();
        Assert.True(records[0].Patient.IsUnknown);
        Assert.Contains(PilotB.DuplicateFlag, records[1].Flags);

        // SpO2 typed 9: the warning fires, the nurse corrects it; the stored value is the corrected one.
        var range = Data.Value.Incidents.Single(i => i.Kind == "range_warning");
        var fixedTriage = Arrivals.Single(a => a.Id == range.ArrivalIds[0]).Triage!;
        Assert.Contains(PilotB.RangeFlag, fixedTriage.Flags);
        Assert.Equal(96, JsonNode.Parse(fixedTriage.Inputs)!["spo2"]!.GetValue<int>());
    }

    [Fact]
    public void Rows_are_synthetic_and_labelled_simulated_pilot()
    {
        Assert.All(Arrivals.Where(a => a.Patient.Name is not null), a => Assert.EndsWith("(syn)", a.Patient.Name, StringComparison.Ordinal));
        Assert.All(Data.Value.Incidents, i => Assert.StartsWith("Simulated pilot", i.Detail, StringComparison.Ordinal));
        Assert.All(Real.Labels().Where(l => l.Path.StartsWith("pilotB.", StringComparison.Ordinal)), l => Assert.StartsWith("simulated pilot", l.Label, StringComparison.Ordinal));
    }

    private static DateTimeOffset At(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, Generator.Ist);

    private static int Urgency(string zone) => zone switch { "red" => 3, "yellow" => 2, _ => 1 };
}
