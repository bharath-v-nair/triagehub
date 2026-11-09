using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Ops.Internal;

/// <summary>One minute of API traffic on this instance: counts, server errors, and a sample of durations for the p95.</summary>
internal sealed record MinuteStats(DateTimeOffset At, int Reads, int Writes, int Errors, double? ReadP95Ms, double? WriteP95Ms, IReadOnlyDictionary<Guid, int> BySite)
{
    public int Requests => Reads + Writes;
}

/// <summary>
/// The last hour of API traffic in one-minute buckets, in memory (S7 live ops). Per instance: one API container in Phase 1; with
/// more instances the ops view would read the OpenTelemetry metrics backend instead (BACKLOG). Durations are sampled (reservoir of
/// <see cref="SampleSize"/> per minute and kind), so the p95 stays cheap at any load.
/// </summary>
internal sealed class RequestStats(TimeProvider time)
{
    public const int Minutes = 60;
    private const int SampleSize = 2048;

    private readonly Bucket[] _buckets = [.. Enumerable.Range(0, Minutes).Select(_ => new Bucket())];

    public void Record(bool write, int status, double milliseconds, Guid? siteId)
    {
        var minute = MinuteOf(time.GetUtcNow());
        var bucket = _buckets[minute % Minutes];
        lock (bucket)
        {
            if (bucket.Minute != minute)
            {
                bucket.Reset(minute);
            }

            bucket.Add(write, status >= 500, milliseconds, siteId);
        }
    }

    /// <summary>The last <see cref="Minutes"/> minutes, oldest first, ending with the current (partial) minute.</summary>
    public IReadOnlyList<MinuteStats> LastHour()
    {
        var current = MinuteOf(time.GetUtcNow());
        var result = new List<MinuteStats>(Minutes);
        for (var minute = current - Minutes + 1; minute <= current; minute++)
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(minute * 60);
            var bucket = _buckets[minute % Minutes];
            lock (bucket)
            {
                result.Add(bucket.Minute == minute ? bucket.Snapshot(at) : new MinuteStats(at, 0, 0, 0, null, null, new Dictionary<Guid, int>()));
            }
        }

        return result;
    }

    /// <summary>The p95 of every sampled duration of one kind over the given minutes (merged samples, not an average of p95s).</summary>
    public double? P95(int lastMinutes, bool write)
    {
        var current = MinuteOf(time.GetUtcNow());
        var all = new List<double>();
        for (var minute = current - lastMinutes + 1; minute <= current; minute++)
        {
            var bucket = _buckets[minute % Minutes];
            lock (bucket)
            {
                if (bucket.Minute == minute)
                {
                    all.AddRange(write ? bucket.WriteSample : bucket.ReadSample);
                }
            }
        }

        return Percentile(all, 0.95);
    }

    public static double? Percentile(List<double> values, double p)
    {
        if (values.Count == 0)
        {
            return null;
        }

        values.Sort();
        return Math.Round(values[Math.Clamp((int)Math.Ceiling(p * values.Count) - 1, 0, values.Count - 1)], 1);
    }

    private static long MinuteOf(DateTimeOffset at) => at.ToUnixTimeSeconds() / 60;

    private sealed class Bucket
    {
        private int _readsSeen;
        private int _writesSeen;

        public long Minute { get; private set; } = -1;

        public int Reads { get; private set; }

        public int Writes { get; private set; }

        public int Errors { get; private set; }

        public List<double> ReadSample { get; } = [];

        public List<double> WriteSample { get; } = [];

        public Dictionary<Guid, int> BySite { get; } = [];

        public void Reset(long minute)
        {
            Minute = minute;
            Reads = Writes = Errors = _readsSeen = _writesSeen = 0;
            ReadSample.Clear();
            WriteSample.Clear();
            BySite.Clear();
        }

        public void Add(bool write, bool error, double milliseconds, Guid? siteId)
        {
            if (write)
            {
                Writes++;
                Sample(WriteSample, ref _writesSeen, milliseconds);
            }
            else
            {
                Reads++;
                Sample(ReadSample, ref _readsSeen, milliseconds);
            }

            Errors += error ? 1 : 0;
            if (siteId is { } site)
            {
                BySite[site] = BySite.GetValueOrDefault(site) + 1;
            }
        }

        public MinuteStats Snapshot(DateTimeOffset at) =>
            new(at, Reads, Writes, Errors, Percentile([.. ReadSample], 0.95), Percentile([.. WriteSample], 0.95), new Dictionary<Guid, int>(BySite));

        /// <summary>Reservoir sampling (Algorithm R): every request has the same chance to be in the sample.</summary>
        private static void Sample(List<double> sample, ref int seen, double value)
        {
            seen++;
            if (sample.Count < SampleSize)
            {
                sample.Add(value);
            }
            else if (Random.Shared.Next(seen) is var slot && slot < SampleSize)
            {
                sample[slot] = value;
            }
        }
    }
}

/// <summary>Times every <c>/api</c> call except the live hub (hours-long connections) and records it in <see cref="RequestStats"/>.</summary>
internal static class RequestStatsMiddleware
{
    public static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments("/api") || path.StartsWithSegments("/api/v1/hubs"))
        {
            await next(context);
            return;
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            // Outside the platform error handler, so the status is final (an exception is already its problem response). A call
            // the client gave up on is not a server error and is left out.
            if (!context.RequestAborted.IsCancellationRequested)
            {
                var write = !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method);
                context.RequestServices.GetRequiredService<RequestStats>().Record(
                    write, context.Response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds, context.RequestServices.GetService<RequestSession>()?.SiteId);
            }
        }
    }
}
