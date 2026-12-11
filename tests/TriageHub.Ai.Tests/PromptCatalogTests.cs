using System.Text.Json.Nodes;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

/// <summary>Prompts are versioned files in git: a change to a shipped version must become a new version.</summary>
public class PromptCatalogTests
{
    [Fact]
    public void Every_feature_has_a_prompt_and_a_schema()
    {
        foreach (var feature in AiFeatures.All)
        {
            var prompt = PromptCatalog.Embedded.Active(feature);
            Assert.False(string.IsNullOrWhiteSpace(prompt.Text));
            Assert.Equal($"{feature}@v{prompt.Version}", prompt.Id);
        }
    }

    [Fact]
    public void Every_shipped_prompt_matches_its_locked_hash()
    {
        var actual = PromptCatalog.Embedded.All.ToDictionary(p => $"{p.Feature}/v{p.Version}", p => p.Hash);

        Assert.True(
            actual.OrderBy(p => p.Key).SequenceEqual(PromptCatalog.Embedded.Lock.OrderBy(p => p.Key)),
            "A prompt or schema changed without a new version, or prompts.lock.json is stale. Add v<n+1> and lock it. Actual: "
            + new JsonObject(actual.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))).ToJsonString());
    }

    /// <summary>ADR 0013: no AI output may carry a zone, colour, priority or category.</summary>
    [Fact]
    public void No_output_schema_has_a_triage_decision_field()
    {
        string[] forbidden = ["zone", "colour", "color", "priority", "category", "urgency", "triage", "acuity"];
        foreach (var prompt in PromptCatalog.Embedded.All)
        {
            var names = PropertyNames(prompt.Schema.Root).ToList();
            Assert.DoesNotContain(names, n => forbidden.Any(f => n.Contains(f, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private static IEnumerable<string> PropertyNames(JsonObject schema) =>
        (schema["properties"]?.AsObject() ?? []).SelectMany(p => PropertyNames(p.Value!.AsObject()).Prepend(p.Key))
            .Concat(schema["items"] is JsonObject items ? PropertyNames(items) : []);
}
