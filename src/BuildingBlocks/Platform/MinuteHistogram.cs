namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Waits as a count per whole minute (index = minutes, the last bucket = 240 min or more), so daily rollups combine into
/// an exact median for any run of days (S8 overview). Written by the synthetic history and read by the overview.
/// </summary>
public static class MinuteHistogram
{
    public const int Buckets = 241;

    /// <summary>The bucket for a wait; a negative wait (clock skew) counts as 0, anything from 240 min up as 240.</summary>
    public static int Bucket(double minutes) => (int)Math.Clamp(Math.Floor(minutes), 0, Buckets - 1);

    /// <summary>The lower median (as SQL <c>percentile_disc(0.5)</c>) of every histogram together; null when they are empty.</summary>
    public static int? Median(IEnumerable<int[]> histograms)
    {
        var total = new long[Buckets];
        foreach (var histogram in histograms)
        {
            for (var i = 0; i < Math.Min(histogram.Length, Buckets); i++)
            {
                total[i] += histogram[i];
            }
        }

        var count = total.Sum();
        long running = 0;
        for (var i = 0; i < Buckets; i++)
        {
            running += total[i];
            if (count > 0 && 2 * running >= count)
            {
                return i;
            }
        }

        return null;
    }
}
