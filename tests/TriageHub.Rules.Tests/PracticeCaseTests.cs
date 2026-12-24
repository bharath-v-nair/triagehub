using System.Text.Json.Nodes;

namespace TriageHub.Rules.Tests;

/// <summary>The practice patients of the training screen (ADR 0043) against every rule version, so that a new version cannot leave one without a zone.</summary>
public sealed class PracticeCaseTests
{
    private static readonly JsonArray Cases = JsonNode.Parse(File.ReadAllText(
        Path.Combine(RulesRepository.Root, "src/Modules/Trial/Internal/Practice/cases.json")))!.AsArray();

    [Fact]
    public void Every_rule_version_gives_each_practice_patient_a_zone()
    {
        var folders = Directory.GetDirectories(RulesRepository.PathOf(""), "v*").Select(d => Path.GetFileName(d)!).Where(d => d != "vendor").ToList();
        Assert.NotEmpty(folders);
        foreach (var version in folders)
        {
            var rules = RulesRepository.RuleVersionJson(version);
            foreach (var practice in Cases)
            {
                var zone = RulesRepository.Evaluator.Evaluate(rules, practice!["inputs"]!.ToJsonString()).Suggestion;
                Assert.True(zone is "red" or "yellow" or "green", $"{version}, {practice["id"]}: {zone}");
            }
        }
    }

    /// <summary>One extra tick fails a practice patient, so the story may not name a finding that is not in the answer.</summary>
    [Theory]
    [InlineData("cough", "minor_symptoms_and_low_risk_conditions_cough_cold_etc")]
    [InlineData(" cut", "abrasions_lacerations")]
    [InlineData("bruise", "contusions_bruises")]
    [InlineData("swelling", "painful_swelling_ulcers")]
    [InlineData("slipped", "fall_from_less_than_3_times_height_of_patient")]
    [InlineData("fell", "fall_from_less_than_3_times_height_of_patient")]
    [InlineData("headache", "headache")]
    [InlineData("chest pain", "chest_pain")]
    [InlineData("fever", "fever")]
    public void A_story_names_only_findings_that_are_part_of_the_answer(string word, string finding)
    {
        foreach (var practice in Cases.Where(c => c!["story"]!.GetValue<string>().Contains(word, StringComparison.OrdinalIgnoreCase)))
        {
            Assert.Contains(finding, practice!["inputs"]!.ToJsonString());
        }
    }
}
