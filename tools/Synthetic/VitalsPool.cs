using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.Modules.Rules;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Synthetic;

/// <summary>Age bands as the rule version sees them (months): the paediatric gap-fill rules switch at 12, 72, 156 and 216.</summary>
public enum AgeBand { Infant, Child1To5, Child6To12, Teen, Adult }

/// <summary>
/// How a triage's inputs were built. Every path but <see cref="Normal"/> is a fail-safe path: a missing, unexpected or
/// impossible input must never make the suggestion less urgent (Red and Yellow stay; Green becomes "incomplete").
/// </summary>
public enum InputPath { Normal, MissingInput, UnexpectedInput, ImpossibleVital }

/// <param name="Inputs">Triage Format answers as the device sends them (ageMonths is replaced per patient within the band).</param>
public sealed record PoolEntry(string Inputs, RuleEvaluation Result);

/// <summary>
/// Rule-consistent vitals (ADR 0008): candidate inputs are drawn for a target zone and kept only when the real evaluator
/// and rule version 1 agree. Each category is built once, lazily, from its own seeded stream, so a pool is deterministic
/// and a dataset of any size needs only a few hundred evaluations.
/// </summary>
public sealed class VitalsPool(ulong seed, int entriesPerCategory = 4)
{
    public const string RuleVersionId = "01930000-0010-7000-8000-000000000001";

    public static readonly string RuleVersionJson = ReadRuleVersion();

    private static readonly IRuleEvaluator Evaluator = new ServiceCollection()
        .AddRulesModule(new ConfigurationBuilder().Build())
        .BuildServiceProvider()
        .GetRequiredService<IRuleEvaluator>();

    private static readonly Dictionary<string, Dictionary<string, List<(string Item, string List)>>> ItemsByZone = ReadItems();

    private static readonly string[] RequiredVitals = ["respiratoryRate", "spo2", "heartRate", "systolicBp"];

    private readonly Dictionary<string, List<PoolEntry>> _categories = [];

    public int Evaluations { get; private set; }

    public static IRuleEvaluator RuleEvaluator => Evaluator;

    /// <summary>The suggestion a path must give for a target zone: fail-safe paths keep Red and Yellow; Green turns incomplete.</summary>
    public static string Expected(string zone, InputPath path) => path != InputPath.Normal && zone == "green" ? "incomplete" : zone;

    public PoolEntry Pick(AgeBand band, string sex, string zone, InputPath path, Rng rng)
    {
        var key = $"{band}|{sex}|{zone}|{path}";
        if (!_categories.TryGetValue(key, out var entries))
        {
            entries = Build(band, sex, zone, path, Rng.For(seed, "pool:" + key));
            _categories[key] = entries;
        }

        return rng.Pick(entries);
    }

    private List<PoolEntry> Build(AgeBand band, string sex, string zone, InputPath path, Rng rng)
    {
        var entries = new List<PoolEntry>();
        var expected = Expected(zone, path);
        for (var attempt = 0; entries.Count < entriesPerCategory; attempt++)
        {
            if (attempt == entriesPerCategory * 40)
            {
                throw new InvalidOperationException($"No inputs give '{expected}' for {band}, {sex}, {zone}, {path}: check the vitals ranges against the rule version.");
            }

            var inputs = Candidate(band, sex, zone, path, rng).ToJsonString();
            Evaluations++;
            var result = Evaluator.Evaluate(RuleVersionJson, inputs);
            if (result.Suggestion == expected)
            {
                entries.Add(new(inputs, result));
            }
        }

        return entries;
    }

    private static JsonObject Candidate(AgeBand band, string sex, string zone, InputPath path, Rng rng)
    {
        var (rr, hr, sbp, dbp) = band switch
        {
            AgeBand.Infant => ((30, 40), (110, 150), (75, 95), ((int, int)?)null),
            AgeBand.Child1To5 => ((22, 30), (90, 125), (85, 105), null),
            AgeBand.Child6To12 => ((18, 24), (75, 110), (95, 115), (55, 75)),
            AgeBand.Teen => ((14, 20), (65, 95), (105, 125), (65, 80)),
            _ when sex == "pregnant" => ((14, 20), (75, 95), (100, 130), (60, 85)),
            _ => ((12, 20), (65, 95), (105, 140), (65, 90)),
        };
        var young = band is AgeBand.Infant or AgeBand.Child1To5;
        var inputs = new JsonObject
        {
            ["ageMonths"] = AgeMonths(band, rng),
            ["sex"] = sex == "pregnant" ? "female" : sex,
            ["pregnancy"] = sex == "pregnant" ? "pregnant" : sex == "female" && band == AgeBand.Adult ? "not_pregnant" : "not_applicable",
            ["airway"] = "patent",
            ["stridor"] = false,
            ["respiratoryRate"] = rng.Between(rr.Item1, rr.Item2),
            ["spo2"] = rng.Between(96, 99),
            ["heartRate"] = rng.Between(hr.Item1, hr.Item2),
            ["systolicBp"] = rng.Between(sbp.Item1, sbp.Item2),
            ["diastolicBp"] = dbp is { } d ? rng.Between(d.Item1, d.Item2) : null,
            ["avpu"] = "alert",
            ["gcs"] = young ? null : 15,
            ["cervicalSpineInjury"] = false,
            ["singleBreathCount"] = null,
            ["grbsMgDl"] = rng.Chance(0.3) ? rng.Between(80, 160) : null,
            ["fetalHeartRate"] = sex == "pregnant" ? rng.Between(120, 160) : null,
            ["burnBsaPercent"] = null,
            ["fallStairs"] = null,
            ["fallHeightMultiple"] = null,
            ["complaints"] = new JsonArray(),
            ["injuries"] = new JsonArray(),
            ["mechanism"] = new JsonArray(),
        };

        if (zone == "red" && rng.Chance(0.4))
        {
            inputs["spo2"] = rng.Between(84, 90);
        }
        else
        {
            var items = ItemsByZone[zone][sex == "pregnant" ? "female" : "any"];
            var (item, list) = rng.Pick(items);
            inputs[list]!.AsArray().Add(item);
        }

        switch (path)
        {
            case InputPath.MissingInput:
                inputs.Remove(rng.Pick(RequiredVitals));
                break;
            case InputPath.UnexpectedInput:
                inputs["airway"] = "not_on_the_form";
                break;
            case InputPath.ImpossibleVital:
                inputs["spo2"] = rng.Between(101, 140);
                break;
        }

        return inputs;
    }

    /// <summary>A representative age in the band; the generator redraws it per patient inside the same band.</summary>
    public static int AgeMonths(AgeBand band, Rng rng) => band switch
    {
        AgeBand.Infant => rng.Between(1, 11),
        AgeBand.Child1To5 => rng.Between(12, 71),
        AgeBand.Child6To12 => rng.Between(72, 155),
        AgeBand.Teen => rng.Between(156, 215),
        _ => rng.Between(18 * 12, 90 * 12),
    };

    private static string ReadRuleVersion()
    {
        using var stream = typeof(RulesModule).Assembly.GetManifestResourceStream("rules/v1/rule-set.json")!;
        return new StreamReader(stream).ReadToEnd();
    }

    /// <summary>The single-item complaint, injury and mechanism rules of each zone, read from the rule version itself.</summary>
    private static Dictionary<string, Dictionary<string, List<(string, string)>>> ReadItems()
    {
        var byZone = new[] { "red", "yellow", "green" }.ToDictionary(z => z, _ => new Dictionary<string, List<(string, string)>> { ["any"] = [], ["female"] = [] });
        foreach (var rule in JsonNode.Parse(RuleVersionJson)!["rules"]!.AsArray())
        {
            var condition = rule!["condition"]!.AsObject();
            var test = condition.ContainsKey("or") ? condition["or"]![0]!.AsObject() : condition;
            if (test["in"] is JsonArray { Count: 2 } args && args[0] is JsonValue item && item.TryGetValue<string>(out var name)
                && args[1]!["var"]?.GetValue<string>() is { } list)
            {
                var zone = rule["zone"]!.GetValue<string>();
                var femaleOnly = name.Contains("amenorrhoea", StringComparison.Ordinal) || name.Contains("pregnancy", StringComparison.Ordinal);
                byZone[zone]["female"].Add((name, list));
                if (!femaleOnly)
                {
                    byZone[zone]["any"].Add((name, list));
                }
            }
        }

        return byZone;
    }
}
