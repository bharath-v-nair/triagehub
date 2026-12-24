using System.Globalization;
using System.IO.Compression;

namespace TriageHub.Synthetic.Tests;

/// <summary>The many-trials files (analysis plan §10) hold the same visits as a data freeze, and the planted effect can be changed.</summary>
public class TrialsTests
{
    private static readonly VitalsPool Pool = new(Outputs.DefaultSeed, 1);

    [Fact]
    public void The_default_seed_gives_the_main_outcome_set_of_the_committed_freeze()
    {
        using var file = new GZipStream(File.OpenRead(Path.Combine(Root(), "analysis", "freeze", "visits.csv.gz")), CompressionMode.Decompress);
        using var text = new StreamReader(file);
        var lines = text.ReadToEnd().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var header = lines[0].Split(',');
        int At(string name) => Array.IndexOf(header, name);
        var (triaged, duplicate) = (At("triaged_at"), At("duplicate_confirmed"));
        var columns = Trials.Header.Split(',').Select(At).ToArray();
        var frozen = lines.Skip(1).Select(l => l.Split(',')).Where(c => c[triaged].Length > 0 && c[duplicate] == "0").Select(c => string.Join(',', columns.Select(i => c[i])));

        Assert.Equal(frozen.Order(StringComparer.Ordinal), Trials.Rows(Parameters.Load(), Outputs.DefaultSeed, Pool).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void With_the_control_minutes_there_is_no_effect_left()
    {
        static double Ratio(Parameters parameters)
        {
            var minutes = Trials.Rows(parameters, 5, Pool).Select(r => r.Split(',')).ToLookup(c => c[2],
                c => Math.Log((DateTimeOffset.Parse(c[4], CultureInfo.InvariantCulture) - DateTimeOffset.Parse(c[3], CultureInfo.InvariantCulture)).TotalMinutes));
            return Math.Exp(minutes["triagehub"].Average() - minutes["control"].Average());
        }

        var parameters = Parameters.Load();
        Assert.InRange(Ratio(parameters), 0.40, 0.52);
        Assert.InRange(Ratio(parameters.With(24, "trial", "doorToTriageMinutes", "triagehub")), 0.90, 1.10);
        Assert.Equal(11, parameters.Number("trial", "doorToTriageMinutes", "triagehub"));
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "TriageHub.slnx")))
        {
            dir = dir.Parent!;
        }

        return dir.FullName;
    }
}
