using System.Text.Json.Nodes;

namespace TriageHub.Modules.Rules.Internal;

/// <param name="Index">The limit's place in the rule: its number among the rule's limits, in reading order.</param>
internal sealed record RuleLimit(int Index, string Input, string Operator, decimal Value);

/// <summary>
/// Reads and changes the numbers a clinician may edit: a comparison between one measured input and a number. Age bands and
/// everything else in a condition stay as they are, so an edit can move a limit but never change a rule's logic.
/// </summary>
internal static class RuleSetEditor
{
    private const string Age = "ageMonths";
    private static readonly string[] Comparisons = ["<", "<=", ">", ">=", "===", "!=="];

    public static JsonObject? Rule(JsonNode definition, string ruleId) =>
        definition["rules"]!.AsArray().Select(r => r!.AsObject()).FirstOrDefault(r => (string?)r["id"] == ruleId);

    public static IReadOnlyList<RuleLimit> Limits(JsonNode rule) =>
        [.. Found(rule["condition"]!).Select((f, i) => new RuleLimit(i, f.Input, f.Operator, f.Operands[f.At]!.GetValue<decimal>()))];

    /// <summary>False when the rule has no limit with this index.</summary>
    public static bool SetLimit(JsonNode rule, int index, decimal value)
    {
        if (Found(rule["condition"]!).ElementAtOrDefault(index) is not { Operands: { } operands } found)
        {
            return false;
        }

        operands[found.At] = JsonValue.Create(value);
        return true;
    }

    private static IEnumerable<(JsonArray Operands, int At, string Input, string Operator)> Found(JsonNode node)
    {
        switch (node)
        {
            case JsonArray array:
                foreach (var found in array.OfType<JsonNode>().SelectMany(Found))
                {
                    yield return found;
                }

                break;
            case JsonObject expression:
                var (op, value) = expression.First();
                if (Comparisons.Contains(op) && value is JsonArray { Count: 2 } pair)
                {
                    for (var at = 0; at < 2; at++)
                    {
                        if (IsNumber(pair[at]) && (string?)(pair[1 - at] as JsonObject)?["var"] is { } input && input != Age)
                        {
                            yield return (pair, at, input, op);
                        }
                    }
                }

                if (value is not null)
                {
                    foreach (var found in Found(value))
                    {
                        yield return found;
                    }
                }

                break;
        }
    }

    private static bool IsNumber(JsonNode? node) => node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number;
}
