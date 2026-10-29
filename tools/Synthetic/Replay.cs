using System.Text;
using Npgsql;

namespace TriageHub.Synthetic;

/// <param name="Arrival">The arrival as it stands right after this event.</param>
public sealed record ReplayEvent(DateTimeOffset At, string Kind, SyntheticArrival Arrival);

/// <summary>
/// Replay (ADR 0008, review S22): streams a freshly generated stretch of one site's day into the live database, sped up,
/// with the outbox events the API would raise so boards and displays update live. It runs for one visitor session (a
/// bounded number of minutes, or until stopped), never around the clock, so a hosted database can sleep in between.
/// </summary>
public static class Replay
{
    public const int MaxMinutes = 120;

    public static IEnumerable<ReplayEvent> Events(SyntheticArrival a)
    {
        yield return new(a.ArrivedAt, "register", a with { Triage = null, FirstDoctorAt = null, Disposition = null });
        if (a.Triage is { } t)
        {
            yield return new(t.ReceivedAt, "triage", a with { FirstDoctorAt = null, Disposition = null });
        }

        if (a.FirstDoctorAt is { } seen && !a.BroughtDead)
        {
            yield return new(seen, "seen", a with { Disposition = null });
        }

        if (a.Disposition is { } d)
        {
            yield return new(d.At, "close", a);
        }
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
