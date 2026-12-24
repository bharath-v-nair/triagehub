using System.Text.Json;
using System.Text.Json.Nodes;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Rules.Internal;

/// <param name="ScreenItems">Null when the case makes no claim about them; the same for <paramref name="Alerts"/>.</param>
internal sealed record GoldenCase(string Id, string Title, JsonObject Inputs, string Suggestion, IReadOnlyList<string> FiredRules,
    IReadOnlyList<string>? ScreenItems, IReadOnlyList<string>? Alerts);

/// <summary>
/// The golden cases (<c>rules/golden/v2-cases.json</c>, embedded). A case passes when the suggestion, the fired rules
/// and, where the case names them, the screening items and alerts are the expected ones; a version's own changed expectations replace the file's (ADR 0035).
/// </summary>
internal static class GoldenCases
{
    private static readonly Lazy<IReadOnlyList<GoldenCase>> Cases = new(Read);

    public static IReadOnlyList<GoldenCase> With(IReadOnlyDictionary<string, ExpectedResult> expected) =>
        [.. Cases.Value.Select(c => expected.TryGetValue(c.Id, out var e) ? c with { Suggestion = e.Suggestion, FiredRules = e.FiredRules, ScreenItems = e.ScreenItems, Alerts = e.Alerts } : c)];

    public static bool Passes(GoldenCase golden, RuleEvaluation result) =>
        result.Suggestion == golden.Suggestion && Same(golden.FiredRules, result.FiredRules)
        && Same(golden.ScreenItems, result.ScreenItems) && Same(golden.Alerts, result.Alerts);

    private static bool Same(IReadOnlyList<string>? expected, IReadOnlyList<string> actual) => expected is null || actual.ToHashSet().SetEquals(expected);

    /// <summary>The ids that fail.</summary>
    public static IReadOnlyList<string> Failures(IRuleEvaluator evaluator, string definition, IReadOnlyDictionary<string, ExpectedResult> expected)
    {
        var cases = With(expected);
        var results = evaluator.EvaluateAll(definition, cases.Select(c => c.Inputs.ToJsonString()));
        return [.. cases.Zip(results).Where(p => !Passes(p.First, p.Second)).Select(p => p.First.Id)];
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
            return new GoldenCase((string)c["id"]!, (string)c["title"]!, inputs, (string)expect["suggestion"]!, expect["firedRules"].Deserialize<string[]>()!,
                expect["screenItems"]?.Deserialize<string[]>(), expect["alerts"]?.Deserialize<string[]>());
        })];
    }
}
