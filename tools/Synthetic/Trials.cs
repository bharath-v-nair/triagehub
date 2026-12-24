using System.Globalization;
using System.Text;

namespace TriageHub.Synthetic;

/// <summary>
/// Many whole demo trials, one file for each seed, to check the method of the study analysis against the effect planted here
/// (<c>docs/research/analysis-plan.md</c> §10). A file holds what the main outcome needs of the visits the plan counts: finished,
/// triaged, and not a planted second registration. No other column, so hundreds of trials stay small.
/// </summary>
public static class Trials
{
    public const string Header = "site,period_index,site_mode,arrived_at,triaged_at";

    /// <summary>Two days after the last day of the last period, so that every stay has ended.</summary>
    public static DateTimeOffset AfterTheTrial(Parameters parameters) =>
        new DateTimeOffset(History.Schedule(parameters).Max(p => p.EndsOn).AddDays(3).ToDateTime(TimeOnly.MinValue), Generator.Ist);

    /// <param name="pool">The vitals do not touch any time or zone, so one pool serves every seed.</param>
    public static IEnumerable<string> Rows(Parameters parameters, ulong seed, VitalsPool pool)
    {
        var schedule = History.Schedule(parameters).ToLookup(p => p.SiteNo);
        var generator = new Generator(parameters, pool, seed);
        foreach (var a in Outputs.Arrivals(generator, parameters.Profile("study"), AfterTheTrial(parameters)))
        {
            var period = schedule[a.SiteNo].FirstOrDefault(p => p.StartsOn <= a.TokenDay && a.TokenDay <= p.EndsOn);
            if (period is not null && a.Triage is { } triage)
            {
                yield return string.Create(CultureInfo.InvariantCulture,
                    $"{a.SiteCode},{period.Index},{period.Mode},{a.ArrivedAt:yyyy-MM-ddTHH:mm:sszzz},{triage.ClinicalAt:yyyy-MM-ddTHH:mm:sszzz}");
            }
        }
    }

    public static void Write(Parameters parameters, ulong firstSeed, int count, string directory)
    {
        Directory.CreateDirectory(directory);
        // Each worker has its own pool: a pool fills itself while it is read. Four workers, because the machine is shared.
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, () => new VitalsPool(Outputs.DefaultSeed, 1), (i, _, pool) =>
        {
            var seed = firstSeed + (ulong)i;
            File.WriteAllText(Path.Combine(directory, FormattableString.Invariant($"trial-{seed}.csv")),
                Header + "\n" + string.Concat(Rows(parameters, seed, pool).Select(r => r + "\n")), new UTF8Encoding(false));
            return pool;
        }, _ => { });
    }
}
