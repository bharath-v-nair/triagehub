using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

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

    /// <summary>One extra tick fails a practice patient, so a story may not name an item of the form that is not in the answer.</summary>
    [Fact]
    public void A_story_names_only_items_that_are_part_of_the_answer()
    {
        var words = Tickable().SelectMany(item => Phrases(item.Label).Select(word => (word, item.Id))).Concat(OtherWords).ToLookup(w => w.Item1, w => w.Item2, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("vertigo", words.Select(w => w.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var practice in Cases)
        {
            var ticked = new[] { "complaints", "injuries", "mechanism" }.SelectMany(list => practice!["inputs"]![list]!.AsArray()).Select(i => i!.GetValue<string>()).ToHashSet();
            foreach (var word in words.Where(w => Regex.IsMatch(practice!["story"]!.GetValue<string>(), $@"\b{Regex.Escape(w.Key)}\b", RegexOptions.IgnoreCase)))
            {
                Assert.True(word.Any(ticked.Contains), $"{practice!["id"]} says \"{word.Key}\", but {string.Join(" or ", word)} is not ticked in its answer");
            }
        }
    }

    /// <summary>What the nurse reads is what the answer expects: a slip in one of the two would make the patient impossible to pass.</summary>
    [Fact]
    public void The_readings_shown_are_the_readings_of_the_answer()
    {
        (string Pattern, string[] Inputs)[] readings =
        [
            (@"Resp\. rate (\d+)", ["respiratoryRate"]), (@"SpO₂ (\d+)%", ["spo2"]), (@"Pulse (\d+)", ["heartRate"]), (@"BP (\d+)/(\d+)", ["systolicBp", "diastolicBp"]),
            (@"GCS (\d+)", ["gcs"]), (@"\((\d+\.\d) °C\)", ["temperatureC"]), (@"Fetal heart rate (\d+)", ["fetalHeartRate"]),
        ];
        foreach (var practice in Cases)
        {
            var found = string.Join("; ", practice!["found"]!.AsArray().Select(f => f!.GetValue<string>()));
            var inputs = practice["inputs"]!.AsObject();
            foreach (var (pattern, names) in readings)
            {
                var match = Regex.Match(found, pattern);
                Assert.True(match.Success == inputs.ContainsKey(names[0]), $"{practice["id"]}: {names[0]} is in one place only");
                for (var i = 0; match.Success && i < names.Length; i++)
                {
                    var shown = decimal.Parse(match.Groups[i + 1].Value, CultureInfo.InvariantCulture);
                    Assert.True(Math.Abs(shown - inputs[names[i]]!.GetValue<decimal>()) <= 0.05m, $"{practice["id"]}: {names[i]} shows {shown}");
                }
            }
        }
    }

    /// <summary>Everyday words for items of the form.</summary>
    private static readonly (string, string)[] OtherWords =
    [
        ("cut", "abrasions_lacerations"), ("bruise", "contusions_bruises"), ("swelling", "painful_swelling_ulcers"), ("rash", "urticaria_or_skin_rash"),
        ("slipped", "fall_from_less_than_3_times_height_of_patient"), ("fell", "fall_from_less_than_3_times_height_of_patient"), ("cough", "minor_symptoms_and_low_risk_conditions_cough_cold_etc"),
    ];

    /// <summary>The items a person ticks: the ids that the newest rules look for in a list.</summary>
    private static IEnumerable<(string Id, string Label)> Tickable() =>
        JsonNode.Parse(RulesRepository.RuleVersionJson(RulesRepository.Versions[^1]))!["rules"]!.AsArray()
            .Where(r => Regex.IsMatch(r!["condition"]!.ToJsonString(), "\"var\":\"(complaints|injuries|mechanism)\""))
            .Select(r => (r!["id"]!.GetValue<string>(), r["label"]!.GetValue<string>()));

    /// <summary>"Acute Pain Abdomen/ Gastroenteritis" is two phrases; the number and the part in brackets are left out.</summary>
    private static IEnumerable<string> Phrases(string label) =>
        Regex.Replace(label, @"^\d+\.\s*|\(.*?\)", "").Split(['/', '&', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length > 3);
}
