using System.Text.Json;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Synthetic;

namespace TriageHub.Synthetic.Tests;

/// <summary>S8 history (step 1.11): the stepped-wedge schedule and the daily rollups of the closed trial days, seeded.</summary>
public class HistoryTests
{
    private static readonly Parameters Real = Parameters.Load();
    private static readonly DateOnly Today = new(2026, 11, 10);

    [Fact]
    public void The_schedule_switches_site_n_in_period_n_on_the_day_its_arrivals_switch()
    {
        var generator = new Generator(Real, new VitalsPool(Outputs.DefaultSeed, entriesPerCategory: 1), Outputs.DefaultSeed);

        var schedule = History.Schedule(Real);

        Assert.Equal(7 * 8, schedule.Count);
        foreach (var site in schedule.GroupBy(p => p.SiteNo))
        {
            var periods = site.OrderBy(p => p.Index).ToList();
            Assert.Equal(Enumerable.Range(0, 8), periods.Select(p => p.Index));
            Assert.All(periods.Zip(periods.Skip(1)), pair => Assert.Equal(pair.First.EndsOn.AddDays(1), pair.Second.StartsOn));
            Assert.All(periods, p => Assert.Equal(p.Index >= site.Key ? "triagehub" : "control", p.Mode));
            Assert.Equal(DateOnly.FromDateTime(generator.SwitchDate(site.Key).DateTime), periods[site.Key].StartsOn);
        }
    }

    [Fact]
    public void The_study_data_shares_no_patient_or_arrival_with_the_live_demo_data_beside_it()
    {
        // At these two times the profiles once drew the same UHID: they used the same random streams.
        List<SyntheticArrival> Of(string profile, string now) => [.. new Generator(Real, new VitalsPool(Outputs.DefaultSeed, entriesPerCategory: 1), Outputs.DefaultSeed)
            .Arrivals(Real.Profile(profile), DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture))];
        var demo = Of("demo", "2026-12-10T17:00+05:30");
        var study = Of("study", "2026-12-25T09:00+05:30");

        Assert.NotEmpty(demo);
        Assert.Contains(study, a => a.ArrivedAt >= demo[0].ArrivedAt);
        Assert.Empty(demo.Select(a => a.Id).Intersect(study.Select(a => a.Id)));
        Assert.Empty(demo.Select(a => a.Patient.Uhid).OfType<string>().Intersect(study.Select(a => a.Patient.Uhid)));
    }

    [Fact]
    public void Rollups_cover_each_closed_day_follow_the_schedule_and_are_seeded()
    {
        var days = History.Days(Real, Outputs.DefaultSeed, Today).ToList();
        var again = History.Days(Real, Outputs.DefaultSeed, Today).ToList();
        var other = History.Days(Real, Outputs.DefaultSeed + 1, Today).ToList();

        Assert.Equal(JsonSerializer.Serialize(days), JsonSerializer.Serialize(again));
        Assert.NotEqual(JsonSerializer.Serialize(days), JsonSerializer.Serialize(other));
        var first = new DateOnly(2026, 7, 1);
        Assert.Equal(7 * Today.DayNumber - 7 * first.DayNumber, days.Count);
        var schedule = History.Schedule(Real);
        Assert.All(days, d =>
        {
            Assert.InRange(d.Day, first, Today.AddDays(-1));
            Assert.InRange(d.Triaged, 0, d.Arrivals);
            Assert.InRange(d.Complete, 0, d.Arrivals);
            Assert.InRange(d.RetriageOnTime, 0, d.RetriageDue);
            Assert.Equal(MinuteHistogram.Buckets, d.DoorToTriage.Length);
            Assert.Equal(d.Triaged, d.DoorToTriage.Sum());
            Assert.Equal(schedule.Single(p => p.SiteNo == d.SiteNo && p.StartsOn <= d.Day && d.Day <= p.EndsOn).Mode, d.SiteMode);
        });
    }

    [Fact]
    public void Rollups_show_the_invented_trial_effect()
    {
        var byMode = History.Days(Real, Outputs.DefaultSeed, Today).GroupBy(d => d.SiteMode).ToDictionary(g => g.Key, g => g.ToList());

        var control = MinuteHistogram.Median(byMode["control"].Select(d => d.DoorToTriage));
        var triageHub = MinuteHistogram.Median(byMode["triagehub"].Select(d => d.DoorToTriage));
        Assert.True(triageHub < control * 0.7, $"control {control}, triagehub {triageHub}");
        double OnTime(List<DaySummary> d) => d.Sum(x => x.RetriageOnTime) / (double)d.Sum(x => x.RetriageDue);
        Assert.True(OnTime(byMode["triagehub"]) > OnTime(byMode["control"]));
    }

    [Theory]
    [InlineData(new[] { 0, 0, 0 }, null)]
    [InlineData(new[] { 0, 1, 0 }, 1)]
    [InlineData(new[] { 2, 0, 2 }, 0)] // lower median of 0,0,2,2 (percentile_disc)
    [InlineData(new[] { 1, 1, 1 }, 1)]
    public void Median_is_the_lower_median_of_whole_minutes(int[] histogram, int? expected) =>
        Assert.Equal(expected, MinuteHistogram.Median([histogram]));
}
