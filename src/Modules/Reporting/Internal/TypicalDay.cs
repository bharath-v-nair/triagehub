using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// The arrivals to expect in each hour of a normal day: how many, from the daily rollup (mean of the closed days in the last
/// 28); and when, from the arrival times of the last 180 days. The rows alone would be wrong where old days keep only a sample
/// of their arrivals, as in the demo data.
/// </summary>
internal sealed record TypicalDay(int Days, double PerDay, IReadOnlyList<double> ByHour)
{
    public const int MinDays = 7;
    public const int MinArrivals = 100;

    private const string Level = """
        select count(*)::int, coalesce(avg(arrivals), 0)::float8 from trial.site_day_summary where site_id = $1 and day >= $2::date - 28 and day < $2::date
        """;

    private const string Shape = """
        select extract(hour from arrived_at at time zone 'Asia/Kolkata')::int, count(*)::int
          from registration.arrival
         where site_id = $1 and not is_training
           and arrived_at >= ($2::date - 180)::timestamp at time zone 'Asia/Kolkata' and arrived_at < $2::date::timestamp at time zone 'Asia/Kolkata'
         group by 1
        """;

    /// <summary>Null when there is too little history to call anything typical.</summary>
    public static async Task<TypicalDay?> ReadAsync(RequestTransaction transaction, Guid siteId, DateOnly today, CancellationToken cancel)
    {
        int days;
        double perDay;
        await using (var level = transaction.CreateCommand(Level, siteId, today))
        await using (var reader = await level.ExecuteReaderAsync(cancel))
        {
            await reader.ReadAsync(cancel);
            (days, perDay) = (reader.GetInt32(0), reader.GetDouble(1));
        }

        var hours = new int[24];
        await using (var shape = transaction.CreateCommand(Shape, siteId, today))
        await using (var reader = await shape.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                hours[reader.GetInt32(0)] = reader.GetInt32(1);
            }
        }

        var total = hours.Sum();
        return days < MinDays || total < MinArrivals ? null : new(days, perDay, [.. hours.Select(h => Math.Round(perDay * h / total, 1))]);
    }

    /// <summary>What a normal day has by this time: the full hours, and the current hour by the minutes gone.</summary>
    public double By(TimeSpan timeOfDay) => Math.Round(ByHour.Take(timeOfDay.Hours).Sum() + (ByHour[timeOfDay.Hours] * timeOfDay.Minutes / 60.0), 1);
}
