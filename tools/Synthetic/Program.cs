using System.Globalization;

namespace TriageHub.Synthetic;

// Synthetic data and replay (ADR 0008). Usage:
//   generate --profile full|trimmed|demo|snapshot [--seed N] [--now ISO-8601] [--out dir]
//   load     [--profile demo] [--seed N] [--connection "..."]   (into the local Compose stack by default)
//   replay   [--site 1] [--speed 10] [--minutes 20] [--connection "..."]
//   live     [--seed N] [--connection "..."] [--close-old true]   (the hosted demo: all sites, real time, until stopped;
//            --close-old ends every visit open for more than a day, never for real data)
//   trials   [--count 200] [--seed 1] [--app-minutes N] [--out dir]   (many whole trials, to check the study analysis)
//   pilot-b  [--seed N] [--connection "..."] [--out dir]   (simulated pilot B, ADR 0030: into its own database, or files)
public static class Cli
{
    public static async Task<int> Main(string[] args)
    {
        const string LocalSystem = "Host=localhost;Port=5432;Database=triagehub;Username=triagehub_system;Password=system-local";

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i + 1 < args.Length; i += 2)
        {
            options[args[i].TrimStart('-')] = args[i + 1];
        }

        string Option(string name, string fallback) => options.GetValueOrDefault(name, fallback);
        var parameters = Parameters.Load();
        var seed = ulong.Parse(Option("seed", Outputs.DefaultSeed.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
        var now = options.TryGetValue("now", out var n) ? DateTimeOffset.Parse(n, CultureInfo.InvariantCulture) : DateTimeOffset.UtcNow;
        var connection = Option("connection", Environment.GetEnvironmentVariable("TRIAGEHUB_SYSTEM_CONNECTION") ?? LocalSystem);

        switch (args.FirstOrDefault())
        {
            case "generate":
                var profile = Option("profile", "demo");
                var directory = Option("out", Path.Combine("tools", "Synthetic", "out", profile));
                Outputs.Generate(parameters, profile, seed, now, directory);
                Console.WriteLine($"Wrote {profile} to {directory}");
                return 0;
            case "load":
                var loaded = await Outputs.LoadAsync(parameters, Option("profile", "demo"), seed, now, connection);
                Console.WriteLine($"Loaded {loaded} synthetic arrivals");
                return 0;
            case "replay":
                var minutes = Math.Min(int.Parse(Option("minutes", "20"), CultureInfo.InvariantCulture), Replay.MaxMinutes);
                var site = int.Parse(Option("site", "1"), CultureInfo.InvariantCulture);
                // A fresh seed per session unless one is given, so each visitor session gets new arrivals.
                var sessionSeed = options.ContainsKey("seed") ? seed : (ulong)now.ToUnixTimeMilliseconds();
                var events = Replay.Plan(parameters, site, sessionSeed, now, Math.Clamp(double.Parse(Option("speed", "10"), CultureInfo.InvariantCulture), 1, 60), minutes);
                using (var stop = new CancellationTokenSource())
                {
                    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
                    Console.WriteLine($"Replaying {events.Count} events at S{site:00} for {minutes} min; Ctrl+C stops");
                    try
                    {
                        await Replay.RunAsync(events, connection, TimeProvider.System, stop.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        Console.WriteLine("Replay stopped");
                    }
                }

                return 0;
            case "live":
                using (var stop = new CancellationTokenSource())
                using (Stop(stop, System.Runtime.InteropServices.PosixSignal.SIGTERM))
                using (Stop(stop, System.Runtime.InteropServices.PosixSignal.SIGINT))
                {
                    Console.WriteLine("Live feed: starting at all sites; SIGTERM or Ctrl+C stops");
                    try
                    {
                        await LiveFeed.RunAsync(parameters, seed, connection, TimeProvider.System, Console.WriteLine, stop.Token, closeOld: bool.Parse(Option("close-old", "false")));
                    }
                    catch (OperationCanceledException)
                    {
                        Console.WriteLine("Live feed stopped");
                    }
                }

                return 0;
            case "trials":
                var trialsOut = Option("out", Path.Combine("tools", "Synthetic", "out", "trials"));
                var trials = int.Parse(Option("count", "200"), CultureInfo.InvariantCulture);
                // 24 minutes is the control median: a trial with no effect.
                var planted = options.TryGetValue("app-minutes", out var appMinutes)
                    ? parameters.With(double.Parse(appMinutes, CultureInfo.InvariantCulture), "trial", "doorToTriageMinutes", "triagehub")
                    : parameters;
                Trials.Write(planted, options.ContainsKey("seed") ? seed : 1, trials, trialsOut);
                Console.WriteLine($"Wrote {trials} trials to {trialsOut}");
                return 0;
            case "pilot-b":
                var weeks = options.TryGetValue("out", out var outDirectory)
                    ? PilotBOutput.Write(parameters, seed, outDirectory)
                    : await PilotBOutput.LoadAsync(parameters, seed, connection);
                Console.WriteLine("Simulated pilot B (S01, 3 Aug - 30 Oct 2026): week, arrivals, coverage, night, complete, median min, duplicates, range, outages");
                foreach (var w in weeks)
                {
                    Console.WriteLine(FormattableString.Invariant(
                        $"  {(w.FromWeek == w.ToWeek ? $"wk {w.FromWeek}" : $"wk {w.FromWeek}-{w.ToWeek}"),-8} {w.Arrivals,6} {w.Coverage,7:P0} {w.NightCoverage,6:P0} {w.Completeness,7:P0} {w.MedianTriageMinutes,6:0.0} {w.DuplicateShare,6:P1} {w.RangeWarnings,5} {w.Outages,3}"));
                }

                return 0;
            default:
                Console.Error.WriteLine("Usage: generate | load | replay | live | trials | pilot-b (see tools/Synthetic/README.md)");
                return 1;
        }
    }

    private static System.Runtime.InteropServices.PosixSignalRegistration Stop(CancellationTokenSource stop, System.Runtime.InteropServices.PosixSignal signal) =>
        System.Runtime.InteropServices.PosixSignalRegistration.Create(signal, context =>
        {
            context.Cancel = true;
            stop.Cancel();
        });
}
