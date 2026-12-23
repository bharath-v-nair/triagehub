using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Rules.Internal;

internal sealed record GoldenCase(string Id, string Title, JsonObject Inputs, string Suggestion, IReadOnlyList<string> FiredRules);

/// <summary>
/// The golden cases (<c>rules/golden/v2-cases.json</c>, embedded). A case passes when the suggestion and the fired rules are
/// the expected ones; a version's own changed expectations replace the file's (ADR 0035).
/// </summary>
internal static class GoldenCases
{
    private static readonly Lazy<IReadOnlyList<GoldenCase>> Cases = new(Read);

    public static IReadOnlyList<GoldenCase> With(IReadOnlyDictionary<string, ExpectedResult> expected) =>
        [.. Cases.Value.Select(c => expected.TryGetValue(c.Id, out var e) ? c with { Suggestion = e.Suggestion, FiredRules = e.FiredRules } : c)];

    public static bool Passes(GoldenCase golden, RuleEvaluation result) =>
        result.Suggestion == golden.Suggestion && result.FiredRules.ToHashSet().SetEquals(golden.FiredRules);

    /// <summary>The ids that fail. Each call lints the whole version (about 30 ms), so the cases run on every core.</summary>
    public static IReadOnlyList<string> Failures(IRuleEvaluator evaluator, string definition, IReadOnlyDictionary<string, ExpectedResult> expected)
    {
        var failed = new ConcurrentBag<string>();
        Parallel.ForEach(With(expected), golden =>
        {
            if (!Passes(golden, evaluator.Evaluate(definition, golden.Inputs.ToJsonString())))
            {
                failed.Add(golden.Id);
            }
        });
        return [.. failed.Order(StringComparer.Ordinal)];
    }

    private static List<GoldenCase> Read()
    {
        var file = JsonNode.Parse(RulesDbContext.Embedded("rules/golden/v2-cases.json"))!;
        return [.. file["cases"]!.AsArray().Select(c =>
        {
            var inputs = file["bases"]![(string)c!["base"]!]!.DeepClone().AsObject();
            foreach (var (key, value) in c["set"]?.AsObject() ?? [])
            {
                inputs[key] = value?.DeepClone();
            }

            foreach (var key in c["omit"]?.AsArray() ?? [])
            {
                inputs.Remove((string)key!);
            }

            var expect = c["expect"]!;
            return new GoldenCase((string)c["id"]!, (string)c["title"]!, inputs, (string)expect["suggestion"]!, expect["firedRules"].Deserialize<string[]>()!);
        })];
    }
}
