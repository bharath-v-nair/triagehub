using System.Text.Json.Nodes;
using static TriageHub.Rules.Tests.RulesRepository;

namespace TriageHub.Rules.Tests;

/// <summary>N30 and ADR 0007: every golden case of every rule version passes on the server host, with output byte-identical to the browser's.</summary>
public class GoldenCaseTests
{
    private static readonly Dictionary<string, JsonObject> GoldenByVersion = Versions.ToDictionary(v => v, Golden);

    private static readonly Dictionary<string, Dictionary<string, string>> Snapshots = Versions.ToDictionary(v => v, v =>
        JsonNode.Parse(Read($"golden/{v}-results.json"))!.AsArray().ToDictionary(r => r!["id"]!.GetValue<string>(), r => r!["result"]!.GetValue<string>()));

    public static TheoryData<string, string> CaseIds
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var version in Versions)
            {
                foreach (var c in Cases(GoldenByVersion[version]))
                {
                    data.Add(version, c["id"]!.GetValue<string>());
                }
            }

            return data;
        }
    }

    public static TheoryData<string> VersionNames => new(Versions);

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Golden_case_passes(string version, string id)
    {
        var (golden, @case) = Find(version, id);
        var expect = @case["expect"]!.AsObject();

        var result = Evaluator.Evaluate(RuleVersionJson(version), InputsJson(golden, @case));

        Assert.Equal(expect["suggestion"]!.GetValue<string>(), result.Suggestion);
        Assert.Equal(Expected(expect, "firedRules"), result.FiredRules.Order(StringComparer.Ordinal));
        AssertIfExpected(expect, "screenItems", result.ScreenItems);
        AssertIfExpected(expect, "alerts", result.Alerts);
        AssertIfExpected(expect, "missingInputs", result.MissingInputs);
        AssertIfExpected(expect, "invalidInputs", result.InvalidInputs);
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Result_is_byte_identical_to_the_browser(string version, string id)
    {
        var (golden, @case) = Find(version, id);
        Assert.Equal(Snapshots[version][id], Evaluator.Evaluate(RuleVersionJson(version), InputsJson(golden, @case)).Json);
    }

    [Theory]
    [MemberData(nameof(VersionNames))]
    public void All_cases_at_once_give_the_same_results_as_one_by_one(string version)
    {
        var golden = Golden(version);
        var cases = Cases(golden).ToList();
        var results = Evaluator.EvaluateAll(RuleVersionJson(version), cases.Select(c => InputsJson(golden, c)));
        Assert.Equal(cases.Select(c => Snapshots[version][c["id"]!.GetValue<string>()]), results.Select(r => r.Json));
    }

    [Fact]
    public void A_broken_version_is_refused_the_same_way_for_many_cases_as_for_one() =>
        Assert.Throws<TriageHub.Modules.Rules.Contracts.RuleVersionInvalidException>(() => Evaluator.EvaluateAll("{}", Enumerable.Repeat("{}", 90)));

    [Theory]
    [MemberData(nameof(VersionNames))]
    public void Snapshot_covers_every_case(string version) =>
        Assert.Equal(Cases(GoldenByVersion[version]).Select(c => c["id"]!.GetValue<string>()), Snapshots[version].Keys);

    [Theory]
    [MemberData(nameof(VersionNames))]
    public void Absent_and_null_inputs_are_the_same(string version)
    {
        var absent = Evaluator.Evaluate(RuleVersionJson(version), """{"ageMonths": 360, "complaints": ["fever"]}""");
        var nulls = Evaluator.Evaluate(RuleVersionJson(version), """{"ageMonths": 360, "complaints": ["fever"], "spo2": null, "gcs": null}""");
        Assert.Equal(absent.Json, nulls.Json);
        Assert.Equal("incomplete", absent.Suggestion);
    }

    [Fact]
    public void Cervical_spine_not_assessed_is_read_as_missing_like_null_and_absent()
    {
        var golden = GoldenByVersion["v2"];
        var adult = golden["bases"]!["adult"]!.AsObject();
        string With(JsonNode? value)
        {
            var inputs = adult.DeepClone().AsObject();
            inputs["cervicalSpine"] = value;
            return inputs.ToJsonString();
        }

        var withoutKey = adult.DeepClone().AsObject();
        withoutKey.Remove("cervicalSpine");
        var results = new[] { With("not_assessed"), With(null), withoutKey.ToJsonString() }.Select(i => Evaluator.Evaluate(RuleVersionJson("v2"), i)).ToList();

        Assert.All(results, r => Assert.Equal(("incomplete", "cervicalSpine"), (r.Suggestion, Assert.Single(r.MissingInputs))));
        Assert.All(results, r => Assert.Empty(r.InvalidInputs));
        Assert.Equal("green", Evaluator.Evaluate(RuleVersionJson("v2"), With("no")).Suggestion);
    }

    private static (JsonObject Golden, JsonObject Case) Find(string version, string id)
    {
        var golden = GoldenByVersion[version];
        return (golden, Cases(golden).Single(c => c["id"]!.GetValue<string>() == id));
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
