using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TriageHub.Modules.Rules.Internal;

/// <param name="Index">The limit's place in the rule: its number among the rule's limits, in reading order.</param>
internal sealed record RuleLimit(int Index, string Input, string Operator, decimal Value);

/// <summary>
/// Reads and changes the numbers a clinician may edit: a comparison between one measured input and a number. Age bands and
/// everything else in a condition stay as they are, so an edit can move a limit but never change a rule's logic.
/// </summary>
internal static partial class RuleSetEditor
{
    private static readonly string[] Ages = ["ageMonths", "ageYears"];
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

    /// <summary>
    /// The nurse reads the label, so its numbers follow the limits: a limit the label named before is named with its new value,
    /// and no number appears that is neither a limit now nor was in the label for another purpose ("6-12 years").
    /// </summary>
    public static bool LabelFits(string oldLabel, IReadOnlyList<RuleLimit> oldLimits, string newLabel, IReadOnlyList<RuleLimit> newLimits)
    {
        var other = Numbers(oldLabel);
        var named = oldLimits.Zip(newLimits).Where(l => other.Contains(l.First.Value)).Select(l => l.Second.Value).ToList();
        foreach (var limit in oldLimits)
        {
            other.Remove(limit.Value);
        }

        var numbers = Numbers(newLabel);
        return named.All(numbers.Contains) && numbers.All(n => other.Contains(n) || newLimits.Any(l => l.Value == n));
    }

    private static List<decimal> Numbers(string label) =>
        [.. NumberPattern().Matches(label).Select(m => decimal.Parse(m.Value, CultureInfo.InvariantCulture))];

    [GeneratedRegex(@"\d+(\.\d+)?")]
    private static partial Regex NumberPattern();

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
                        if (IsNumber(pair[at]) && (string?)(pair[1 - at] as JsonObject)?["var"] is { } input && !Ages.Contains(input))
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
