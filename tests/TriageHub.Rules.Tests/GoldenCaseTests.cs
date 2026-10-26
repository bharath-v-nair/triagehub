using System.Text.Json.Nodes;
using static TriageHub.Rules.Tests.RulesRepository;

namespace TriageHub.Rules.Tests;

/// <summary>N30 and ADR 0007: every golden case passes on the server host, with output byte-identical to the browser's.</summary>
public class GoldenCaseTests
{
    public static TheoryData<string> CaseIds => new(Cases.Select(c => c["id"]!.GetValue<string>()));

    private static readonly Dictionary<string, string> Snapshot = JsonNode.Parse(Read("golden/v1-results.json"))!.AsArray()
        .ToDictionary(r => r!["id"]!.GetValue<string>(), r => r!["result"]!.GetValue<string>());

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Golden_case_passes(string id)
    {
        var golden = Cases.Single(c => c["id"]!.GetValue<string>() == id);
        var expect = golden["expect"]!.AsObject();

        var result = Evaluator.Evaluate(RuleVersionJson, InputsJson(golden));

        Assert.Equal(expect["suggestion"]!.GetValue<string>(), result.Suggestion);
        Assert.Equal(Expected(expect, "firedRules"), result.FiredRules.Order(StringComparer.Ordinal));
        AssertIfExpected(expect, "screenItems", result.ScreenItems);
        AssertIfExpected(expect, "alerts", result.Alerts);
        AssertIfExpected(expect, "missingInputs", result.MissingInputs);
        AssertIfExpected(expect, "invalidInputs", result.InvalidInputs);
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Result_is_byte_identical_to_the_browser(string id)
    {
        var golden = Cases.Single(c => c["id"]!.GetValue<string>() == id);
        Assert.Equal(Snapshot[id], Evaluator.Evaluate(RuleVersionJson, InputsJson(golden)).Json);
    }

    [Fact]
    public void Snapshot_covers_every_case() => Assert.Equal(Cases.Select(c => c["id"]!.GetValue<string>()), Snapshot.Keys);

    [Fact]
    public void Absent_and_null_inputs_are_the_same()
    {
        var absent = Evaluator.Evaluate(RuleVersionJson, """{"ageMonths": 360, "complaints": ["fever"]}""");
        var nulls = Evaluator.Evaluate(RuleVersionJson, """{"ageMonths": 360, "complaints": ["fever"], "spo2": null, "gcs": null}""");
        Assert.Equal(absent.Json, nulls.Json);
        Assert.Equal("incomplete", absent.Suggestion);
    }

    private static IEnumerable<string> Expected(JsonObject expect, string key) =>
        expect[key]!.AsArray().Select(x => x!.GetValue<string>());

    private static void AssertIfExpected(JsonObject expect, string key, IReadOnlyList<string> actual)
    {
        if (expect.ContainsKey(key))
        {
            Assert.Equal(Expected(expect, key), actual.Order(StringComparer.Ordinal));
        }
    }
}
