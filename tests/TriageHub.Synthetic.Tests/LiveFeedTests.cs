using TriageHub.Synthetic;

namespace TriageHub.Synthetic.Tests;

/// <summary>Step 1.14: the hosted demo's live feed. Every IST hour at all seven sites, with each stay played to its end, the same
/// on every restart so a container that wakes up again replays the same patients.</summary>
public class LiveFeedTests
{
    private static readonly DateTimeOffset Hour = new(2026, 11, 10, 9, 0, 0, Generator.Ist);

    private static readonly VitalsPool Pool = new(Outputs.DefaultSeed, entriesPerCategory: 2);

    [Fact]
    public void An_hour_brings_arrivals_at_all_seven_sites_and_plays_each_stay_to_its_end()
    {
        var events = LiveFeed.HourEvents(Parameters.Load(), Pool, Outputs.DefaultSeed, Hour);

        var registers = events.Where(e => e.Kind == "register").ToList();
        Assert.All(registers, e => Assert.InRange(e.At, Hour, Hour.AddHours(1)));
        Assert.Equal(7, registers.Select(e => e.Arrival.SiteNo).Distinct().Count());
        // Stays run past the hour: closes come later instead of being cut off at the window's end.
        Assert.Contains(events, e => e.Kind == "close" && e.At > Hour.AddHours(1));
        Assert.True(events.Count(e => e.Kind == "close") > registers.Count / 2, "most arrivals should be closed");
    }

    [Fact]
    public void Each_arrival_keeps_its_event_order_even_when_a_late_entry_has_an_earlier_clock_time()
    {
        var events = LiveFeed.HourEvents(Parameters.Load(), Pool, Outputs.DefaultSeed, Hour);
        // Re-triages and the doctor's first look interleave by time between the triage and the close.
        var order = new[] { "register", "triage", "retriage", "seen", "close" };
        int Rank(string kind) => kind is "retriage" or "seen" ? 2 : Array.IndexOf(order, kind);

        Assert.All(events.GroupBy(e => e.Arrival.Id), arrival =>
        {
            var list = arrival.ToList();
            Assert.Equal(list.OrderBy(e => Rank(e.Kind)).Select(e => e.Kind), list.Select(e => e.Kind));
            Assert.Equal(list.OrderBy(e => e.At).Select(e => e.At), list.Select(e => e.At));
        });
    }

    [Fact]
    public void The_same_hour_gives_the_same_patients_on_every_restart()
    {
        var first = LiveFeed.HourEvents(Parameters.Load(), Pool, Outputs.DefaultSeed, Hour);
        var again = LiveFeed.HourEvents(Parameters.Load(), Pool, Outputs.DefaultSeed, Hour);
        var next = LiveFeed.HourEvents(Parameters.Load(), Pool, Outputs.DefaultSeed, Hour.AddHours(1));

        Assert.Equal(first.Select(e => (e.Arrival.Id, e.Kind, e.At)), again.Select(e => (e.Arrival.Id, e.Kind, e.At)));
        Assert.Empty(first.Select(e => e.Arrival.Id).Intersect(next.Select(e => e.Arrival.Id)));
    }

    [Fact]
    public void Due_events_come_out_in_time_order_and_only_once()
    {
        var feed = new LiveFeed(Parameters.Load(), Pool, Outputs.DefaultSeed, Hour.AddHours(-2));

        var firstBatch = feed.TakeDue(Hour);
        var secondBatch = feed.TakeDue(Hour.AddMinutes(30));

        Assert.NotEmpty(firstBatch);
        Assert.NotEmpty(secondBatch);
        Assert.All(firstBatch, e => Assert.True(e.At <= Hour));
        Assert.All(secondBatch, e => Assert.InRange(e.At, Hour.AddTicks(1), Hour.AddMinutes(30)));
        Assert.Equal(firstBatch.Concat(secondBatch).OrderBy(e => e.At).Select(e => e.At), firstBatch.Concat(secondBatch).Select(e => e.At));
        Assert.True(feed.NextAt > Hour.AddMinutes(30));
    }

    [Theory]
    [InlineData(null, 12)] // an empty database: the last 12 hours
    [InlineData(1, 13)] // written an hour ago: 12 hours before that
    [InlineData(20, 32)] // asleep for 20 hours: 12 hours before the last arrival, so its open stays are closed
    [InlineData(100, 48)] // asleep for days: capped at 48 hours
    public void A_restart_starts_12_hours_before_the_last_arrival_within_limits(int? hoursSinceLastArrival, int expectedHoursBack)
    {
        var now = Hour.AddMinutes(17);
        var last = hoursSinceLastArrival is { } h ? now.AddHours(-h) : (DateTimeOffset?)null;

        Assert.Equal(now.AddHours(-expectedHoursBack), LiveFeed.BackfillFrom(now, last));
    }
}
