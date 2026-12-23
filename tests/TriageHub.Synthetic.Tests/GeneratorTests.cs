using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TriageHub.Synthetic;
using YamlDotNet.RepresentationModel;

namespace TriageHub.Synthetic.Tests;

/// <summary>ADR 0008: seeded and deterministic, rule-consistent vitals, planted errors with a manifest, the trial effect.</summary>
public partial class GeneratorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 29, 12, 0, 0, Generator.Ist);

    // Planted errors and fail-safe paths at 5% each, so a small window has every kind.
    private static readonly Parameters Dense = new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "parameters.yaml"))
        .Replace(": 0.01\n", ": 0.05\n", StringComparison.Ordinal).Replace(": 0.005\n", ": 0.05\n", StringComparison.Ordinal)
        .Replace("missingInput: 0.03, unexpectedInput: 0.01", "missingInput: 0.05, unexpectedInput: 0.05", StringComparison.Ordinal));

    private static readonly VitalsPool SharedPool = new(Outputs.DefaultSeed, entriesPerCategory: 2);

    private static readonly Lazy<(SyntheticArrival[] Arrivals, List<PlantedError> Manifest)> Day = new(() =>
    {
        var generator = new Generator(Dense, SharedPool, Outputs.DefaultSeed);
        var arrivals = generator.Arrivals(new Profile("test", null, 24, 1.0, null, 2), Now).ToArray();
        return (arrivals, generator.Manifest);
    });

    [Fact]
    public void Same_seed_gives_byte_identical_files_and_another_seed_does_not()
    {
        var parameters = Parameters.Load();
        string Run(ulong seed)
        {
            var directory = Directory.CreateTempSubdirectory("synthetic-").FullName;
            Outputs.Generate(parameters, "snapshot", seed, Now, directory, poolSize: 2);
            var hashes = string.Join("\n", Directory.GetFiles(directory).Order(StringComparer.Ordinal)
                .Select(f => $"{Path.GetFileName(f)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))}"));
            Directory.Delete(directory, recursive: true);
            return hashes;
        }

        var first = Run(7);

        Assert.Contains("snapshot.json", first, StringComparison.Ordinal);
        Assert.Contains("data.sql", first, StringComparison.Ordinal);
        Assert.Equal(first, Run(7));
        Assert.NotEqual(first, Run(8));
    }

    [Fact]
    public void Manifest_lists_exactly_the_planted_errors()
    {
        var (arrivals, manifest) = Day.Value;

        // Each kind found by looking at the data itself, not at how it was made.
        var found = arrivals.SelectMany(a => Detect(a).Select(kind => (kind, a.Id))).ToHashSet();
        var listed = manifest.Select(e => (e.Kind, e.ArrivalId)).ToHashSet();

        Assert.Equal(manifest.Count, listed.Count);
        Assert.Equal(found.Order().ToArray(), listed.Order().ToArray());
        Assert.Equal(["impossible_vital", "late_entry", "override_reason_missing", "phone_skip_reason_missing", "temperature_missing"], listed.Select(e => e.Kind).Distinct().Order());
    }

    [Fact]
    public void Every_triage_matches_rule_version_1_and_is_confirmed_less_urgent_only_as_a_nurse_may_lower_it()
    {
        foreach (var a in Day.Value.Arrivals.Where(a => a.Triage is not null))
        {
            var t = a.Triage!;
            var result = VitalsPool.RuleEvaluator.Evaluate(VitalsPool.RuleVersionJson, t.Inputs);

            Assert.Equal(t.Suggested, result.Suggestion);
            Assert.Equal(t.Result, result.Json);
            if (Rank(t.Confirmed) < Rank(t.Suggested))
            {
                // ADR 0023: a Nurse lowers Yellow to Green only, with a reason code; never Red, never on a fail-safe path.
                Assert.Equal(("yellow", "green", InputPath.Normal, "triagehub"), (t.Suggested, t.Confirmed, t.Path, a.SiteMode));
                Assert.Contains(t.OverrideReasonCode, Reasons);
                Assert.Null(t.OverrideReason);
            }
            else
            {
                Assert.Null(t.OverrideReasonCode);
            }
        }
    }

    [Fact]
    public void The_demo_profile_lowers_a_few_percent_of_triages_with_realistic_reasons_and_notes_where_required()
    {
        var generator = new Generator(Parameters.Load(), SharedPool, Outputs.DefaultSeed);
        var triages = generator.Arrivals(Parameters.Load().Profile("demo"), Now).Where(a => a.Triage is not null).Select(a => a.Triage!).ToArray();
        var lowered = triages.Where(t => t.OverrideReasonCode is not null).ToArray();

        // First triages only; the overview also counts re-triages (Yellow every 15 min, Green every 60), so it shows about a third.
        var rate = (double)lowered.Length / triages.Length;
        Assert.InRange(rate, 0.02, 0.12);
        Assert.All(lowered, t => Assert.Equal(("yellow", "green"), (t.Suggested, t.Confirmed)));
        Assert.True(lowered.Select(t => t.OverrideReasonCode).Distinct().Count() >= 2, "only one reason used");
        // clinical_judgement and other need a note (ADR 0023 §4); the others carry none.
        Assert.All(lowered.Where(t => !t.Flags.Contains("override_reason_missing")),
            t => Assert.Equal(t.OverrideReasonCode is "clinical_judgement" or "other", t.OverrideNote is not null));
    }

    [Fact]
    public void Data_covers_every_zone_and_every_fail_safe_path()
    {
        var arrivals = Day.Value.Arrivals;
        var triages = arrivals.Where(a => a.Triage is not null).Select(a => a.Triage!).ToArray();

        Assert.Equal(["green", "incomplete", "red", "yellow"], triages.Select(t => t.Suggested).Distinct().Order());
        Assert.Contains(arrivals, a => a.Zone == "black");
        Assert.Contains(arrivals, a => a.Triage is null && a.Status == "waiting");
        Assert.Equal(Enum.GetValues<InputPath>(), triages.Select(t => t.Path).Distinct().Order());

        // A missing, unexpected or impossible input never yields Green (review: clinical rules fail safe).
        var failSafe = triages.Where(t => t.Path != InputPath.Normal).ToArray();
        Assert.All(failSafe, t => Assert.NotEqual("green", t.Suggested));
        Assert.Contains(failSafe, t => t.Suggested == "red");
        Assert.Contains(failSafe, t => t.Suggested == "yellow");
    }

    [Fact]
    public void Names_phones_uhids_and_addresses_are_obviously_synthetic()
    {
        var patients = Day.Value.Arrivals.Select(a => a.Patient).Distinct().ToArray();

        Assert.All(patients.Where(p => p.Name is not null), p => Assert.EndsWith(" (syn)", p.Name, StringComparison.Ordinal));
        Assert.All(patients.Where(p => p.Address is not null), p => Assert.EndsWith(" (syn)", p.Address, StringComparison.Ordinal));
        // +91 0xxxx xxxxx: no Indian mobile number starts with 0 (data-model.md, synthetic data rules).
        Assert.All(patients.Where(p => p.Phone is not null), p => Assert.Matches(SyntheticPhone(), p.Phone!));
        Assert.All(patients.Where(p => p.Uhid is not null), p => Assert.Matches(SyntheticUhid(), p.Uhid!));
        Assert.Contains(patients, p => p.IsUnknown);
    }

    [Fact]
    public void Door_to_triage_is_shorter_after_the_site_switches_to_TriageHub()
    {
        var generator = new Generator(Parameters.Load(), SharedPool, Outputs.DefaultSeed);
        var switchDate = generator.SwitchDate(1);
        var profile = new Profile("trial", 40, null, 0.5, DateOnly.FromDateTime(switchDate.DateTime).AddDays(19), 1);

        var minutes = generator.Arrivals(profile, Now).Where(a => a.Triage is not null)
            .GroupBy(a => a.SiteMode)
            .ToDictionary(g => g.Key, g => Median(g.Select(a => (a.Triage!.PerformedAt - a.ArrivedAt).TotalMinutes)));

        Assert.True(minutes["triagehub"] < minutes["control"] * 0.7, $"control {minutes["control"]:0.0}, triagehub {minutes["triagehub"]:0.0}");
        Assert.True(generator.SwitchDate(2) > switchDate);
    }

    [Fact]
    public void Every_number_in_the_parameter_file_has_a_source_label()
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "parameters.yaml"))));
        var unlabelled = new List<string>();
        void Walk(YamlNode node, string path, bool labelled)
        {
            switch (node)
            {
                case YamlMappingNode map:
                    var here = labelled || map.Children.ContainsKey("label");
                    foreach (var (key, child) in map.Children)
                    {
                        Walk(child, $"{path}.{key}", here);
                    }

                    break;
                case YamlSequenceNode list:
                    foreach (var child in list)
                    {
                        Walk(child, path + "[]", labelled);
                    }

                    break;
                case YamlScalarNode { Value: { } value } when !labelled && double.TryParse(value, CultureInfo.InvariantCulture, out _):
                    unlabelled.Add(path);
                    break;
            }
        }

        // Profiles are window sizes, not data parameters.
        foreach (var (key, child) in ((YamlMappingNode)stream.Documents[0].RootNode).Children.Where(c => c.Key.ToString() != "profiles"))
        {
            Walk(child, key.ToString(), false);
        }

        Assert.Empty(unlabelled);
        Assert.Equal("invented trial effect", Parameters.Load().Labels().Single(l => l.Path == "trial.doorToTriageMinutes").Label);
    }

    [Fact]
    public void A_missing_unexpected_or_impossible_input_never_lowers_the_suggestion()
    {
        // Start from inputs that give Red or Yellow, then break them the way the fail-safe paths do, and evaluate again.
        var rng = new Rng(3);
        foreach (var zone in new[] { "red", "yellow" })
        {
            foreach (var sex in new[] { "male", "female", "pregnant" })
            {
                var entry = SharedPool.Pick(AgeBand.Adult, sex, zone, InputPath.Normal, rng);
                var inputs = JsonNode.Parse(entry.Inputs)!.AsObject();
                // A zone that comes from a ticked item must survive; one that comes from the broken vital itself cannot, but then
                // the result is "incomplete", never Green.
                var fromItem = new[] { "complaints", "injuries", "mechanism" }.Any(list => inputs[list]!.AsArray().Count > 0);
                foreach (var broken in Broken(inputs))
                {
                    var after = VitalsPool.RuleEvaluator.Evaluate(VitalsPool.RuleVersionJson, broken).Suggestion;
                    Assert.NotEqual("green", after);
                    Assert.True(!fromItem || Rank(after) >= Rank(entry.Result.Suggestion), $"{entry.Result.Suggestion} became {after}: {broken}");
                }
            }
        }
    }

    [Fact]
    public void The_demo_profile_with_the_real_parameters_covers_every_zone_and_has_unique_uhids()
    {
        var generator = new Generator(Parameters.Load(), SharedPool, Outputs.DefaultSeed);
        var arrivals = generator.Arrivals(Parameters.Load().Profile("demo"), Now).ToArray();
        var triages = arrivals.Where(a => a.Triage is not null).Select(a => a.Triage!).ToArray();

        Assert.Equal(["green", "incomplete", "red", "yellow"], triages.Select(t => t.Suggested).Distinct().Order());
        // A death is rare (about 1 in 100 arrivals), so one 8-hour window can have none: look at three.
        Assert.Contains(Enumerable.Range(0, 3).SelectMany(n => new Generator(Parameters.Load(), SharedPool, Outputs.DefaultSeed + (ulong)n)
            .Arrivals(Parameters.Load().Profile("demo"), Now)), a => a.Zone == "black");
        Assert.Contains(triages, t => t.Path == InputPath.MissingInput);
        Assert.Contains(triages, t => t.OverrideReason is not null && t.Confirmed != t.Suggested && t.Suggested != "incomplete");
        Assert.NotEmpty(generator.Manifest);
        var uhids = arrivals.Where(a => a.NewPatient && a.Patient.Uhid is not null).Select(a => a.Patient.Uhid).ToArray();
        Assert.Equal(uhids.Length, uhids.Distinct().Count());
    }

    private static IEnumerable<string> Broken(JsonObject inputs)
    {
        foreach (var vital in new[] { "respiratoryRate", "spo2", "heartRate", "systolicBp" })
        {
            var missing = inputs.DeepClone().AsObject();
            missing.Remove(vital);
            yield return missing.ToJsonString();
        }

        var unexpected = inputs.DeepClone().AsObject();
        unexpected["airway"] = "not_on_the_form";
        yield return unexpected.ToJsonString();
        var impossible = inputs.DeepClone().AsObject();
        impossible["spo2"] = 130;
        yield return impossible.ToJsonString();
    }

    [Fact]
    public void Replay_plans_one_session_in_order_with_each_arrival_registered_first()
    {
        var events = Replay.Plan(Parameters.Load(), site: 1, seed: 11, Now, speed: 10, minutes: 15);

        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.InRange(e.At, Now, Now.AddMinutes(15)));
        Assert.Equal(events.OrderBy(e => e.At).Select(e => e.At), events.Select(e => e.At));
        Assert.All(events, e => Assert.Equal(1, e.Arrival.SiteNo));
        Assert.All(events.GroupBy(e => e.Arrival.Id), g => Assert.Equal("register", g.First().Kind));
        Assert.Contains(events, e => e.Kind == "triage");
    }

    private static IEnumerable<string> Detect(SyntheticArrival a)
    {
        if (a.Patient.Phone is null && a.PhoneSkipReason is null)
        {
            yield return "phone_skip_reason_missing";
        }

        if (a.Triage is not { } t)
        {
            yield break;
        }

        var inputs = JsonNode.Parse(t.Inputs)!.AsObject();
        if (!inputs.ContainsKey("temperatureC"))
        {
            yield return "temperature_missing";
        }

        if (inputs["spo2"]?.GetValue<int>() > 100)
        {
            yield return "impossible_vital";
        }

        if (t.ReceivedAt - t.PerformedAt > TimeSpan.FromHours(1))
        {
            yield return "late_entry";
        }

        if (t.Confirmed != t.Suggested && t.OverrideReason is null && t.OverrideNote is null && t.OverrideReasonCode is null or "other")
        {
            yield return "override_reason_missing";
        }
    }

    private static readonly string[] Reasons = ["remeasured_normal", "normal_for_patient", "wrong_reading", "doctor_advised", "clinical_judgement", "other"];

    private static int Rank(string zone) => zone switch { "red" => 3, "yellow" => 2, "incomplete" => 1, _ => 0 };

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    [GeneratedRegex(@"^\+91 0\d{4} \d{5}$")]
    private static partial Regex SyntheticPhone();

    [GeneratedRegex(@"^SYN[0-9A-F]{16}$")]
    private static partial Regex SyntheticUhid();
}
