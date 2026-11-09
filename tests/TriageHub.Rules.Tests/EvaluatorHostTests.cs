using System.Text.Json.Nodes;
using TriageHub.Modules.Rules;
using TriageHub.Modules.Rules.Contracts;
using static TriageHub.Rules.Tests.RulesRepository;

namespace TriageHub.Rules.Tests;

/// <summary>ADR 0015 B1 / S24: the server embeds the same bytes the browser loads, and refuses rule versions that fail lint.</summary>
public class EvaluatorHostTests
{
    [Theory]
    [InlineData("rules/vendor/json-logic.js", "vendor/json-logic.js")]
    [InlineData("rules/src/evaluator.js", "src/evaluator.js")]
    public void Embedded_file_is_byte_identical_to_the_shared_file(string resource, string path)
    {
        using var embedded = typeof(RulesModule).Assembly.GetManifestResourceStream(resource)!;
        using var shared = File.OpenRead(PathOf(path));
        Assert.Equal(Sha256(shared), Sha256(embedded));
    }

    [Fact]
    public void Embedded_json_logic_matches_the_pinned_hash()
    {
        var pinned = Read("vendor/SHA256SUMS").Split(' ', 2)[0];
        using var embedded = typeof(RulesModule).Assembly.GetManifestResourceStream("rules/vendor/json-logic.js")!;
        Assert.Equal(pinned, Sha256(embedded));
    }

    [Theory]
    [InlineData("v1")]
    [InlineData("v2")]
    public void Published_rule_version_passes_lint(string version) => Assert.Empty(Evaluator.Lint(RuleVersionJson(version)));

    [Theory]
    [InlineData("""{"===": [{"var": "cervicalSpine"}, "not_assessed"]}""", "is read as missing")]
    [InlineData("""{"===": [{"var": "cervicalSpine"}, "yes"]}""", "is not a value of the input")]
    public void Rule_on_an_answer_that_is_not_a_declared_value_is_refused(string condition, string problem)
    {
        var version = JsonNode.Parse(RuleVersionJson("v2"))!.AsObject();
        version["rules"]![0]!["condition"] = JsonNode.Parse(condition);
        Assert.Contains(Evaluator.Lint(version.ToJsonString()), p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"!==": [{"var": "airway"}, "patent"]}""", "can hold for a missing value")]
    [InlineData("""{"!": {"in": ["chest_pain", {"var": "complaints"}]}}""", "! is not allowed")]
    [InlineData("""{"in": ["male", {"var": "sex"}]}""", "in needs a string and a list input")]
    public void Condition_that_can_fire_on_a_missing_value_is_refused(string condition, string problem)
    {
        var version = JsonNode.Parse(RuleVersionJson("v1"))!.AsObject();
        version["rules"]![0]!["condition"] = JsonNode.Parse(condition);
        Assert.Contains(Evaluator.Lint(version.ToJsonString()), p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void Malformed_inputs_are_an_argument_error() =>
        Assert.Throws<ArgumentException>(() => Evaluator.Evaluate(RuleVersionJson("v1"), "{not json"));

    [Fact]
    public void Unguarded_comparison_is_refused()
    {
        var version = JsonNode.Parse(RuleVersionJson("v1"))!.AsObject();
        version["rules"]![0]!["condition"] = JsonNode.Parse("""{"<": [{"var": "spo2"}, 95]}""");

        Assert.Contains(Evaluator.Lint(version.ToJsonString()), p => p.Contains("without a preceding !== null guard", StringComparison.Ordinal));
        Assert.Throws<RuleVersionInvalidException>(() => Evaluator.Evaluate(version.ToJsonString(), "{}"));
    }
}
