using System.Text.Json.Nodes;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

public class OutputSchemaTests
{
    private static readonly OutputSchema Vitals = PromptCatalog.Embedded.Active(AiFeatures.VoiceVitals).Schema;

    [Fact]
    public void A_valid_answer_has_no_errors()
    {
        var answer = JsonNode.Parse("""{"heartRate":{"value":112,"heard":"pulse one twelve"},"temperature":{"value":38.4,"heard":"temp 38.4"}}""");

        Assert.Empty(Vitals.Validate(answer));
    }

    [Fact]
    public void An_empty_object_is_valid_because_nothing_was_heard()
    {
        Assert.Empty(Vitals.Validate(new JsonObject()));
    }

    [Fact]
    public void A_field_the_schema_does_not_have_is_rejected_as_unknown()
    {
        var answer = JsonNode.Parse("""{"heartRate":{"value":112,"heard":"pulse 112"},"zone":{"value":1,"heard":"red"}}""");

        var error = Assert.Single(Vitals.Validate(answer));
        Assert.Equal(SchemaErrorKind.UnknownField, error.Kind);
        Assert.Equal("$", error.Path);
    }

    [Theory]
    [InlineData("""{"heartRate":{"value":40000,"heard":"x"}}""", "Maximum", "$.heartRate.value")]
    [InlineData("""{"temperature":{"value":-2,"heard":"x"}}""", "Minimum", "$.temperature.value")]
    [InlineData("""{"heartRate":{"value":112.5,"heard":"x"}}""", "Type", "$.heartRate.value")]
    [InlineData("""{"heartRate":{"value":"112","heard":"x"}}""", "Type", "$.heartRate.value")]
    [InlineData("""{"heartRate":{"value":112}}""", "Required", "$.heartRate")]
    [InlineData("""{"heartRate":{"value":112,"heard":""}}""", "MinLength", "$.heartRate.heard")]
    [InlineData("""[1,2]""", "Type", "$")]
    public void Wrong_type_range_or_missing_part_is_an_error(string json, string kind, string path)
    {
        var error = Assert.Single(Vitals.Validate(JsonNode.Parse(json)));
        Assert.Equal(Enum.Parse<SchemaErrorKind>(kind), error.Kind);
        Assert.Equal(path, error.Path);
    }

    [Fact]
    public void A_null_answer_is_a_type_error()
    {
        Assert.Equal(SchemaErrorKind.Type, Assert.Single(Vitals.Validate(null)).Kind);
    }

    [Fact]
    public void Enums_and_arrays_are_checked()
    {
        var schema = OutputSchema.Parse(JsonNode.Parse("""
            {"type":"object","additionalProperties":false,"required":["kind","tags"],
             "properties":{"kind":{"type":"string","enum":["a","b"]},
                           "tags":{"type":"array","maxItems":2,"items":{"type":"string","maxLength":3}}}}
            """)!);

        Assert.Empty(schema.Validate(JsonNode.Parse("""{"kind":"a","tags":["x"]}""")));
        Assert.Equal(
            [SchemaErrorKind.Enum, SchemaErrorKind.MaxLength, SchemaErrorKind.MaxItems],
            schema.Validate(JsonNode.Parse("""{"kind":"c","tags":["x","y","long"]}""")).Select(e => e.Kind).Order());
    }

    [Fact]
    public void A_schema_object_that_allows_extra_fields_is_refused_when_loaded()
    {
        var error = Assert.Throws<InvalidOperationException>(() => OutputSchema.Parse(JsonNode.Parse("""{"type":"object","properties":{}}""")!));
        Assert.Contains("additionalProperties", error.Message);
    }

    [Fact]
    public void A_keyword_the_validator_does_not_enforce_is_refused_when_loaded()
    {
        var error = Assert.Throws<InvalidOperationException>(() => OutputSchema.Parse(JsonNode.Parse("""{"type":"string","pattern":"^a$"}""")!));
        Assert.Contains("pattern", error.Message);
    }
}
