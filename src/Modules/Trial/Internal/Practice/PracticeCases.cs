using System.Text.Json;
using System.Text.Json.Nodes;

namespace TriageHub.Modules.Trial.Internal.Practice;

/// <summary>A made-up patient for training mode (ADR 0043). It lives in the code, never in a clinical table.</summary>
/// <param name="Token">P1, P2, …: no real token looks like it.</param>
/// <param name="Found">What the examination finds, in words, for the person who practises.</param>
/// <param name="Inputs">The same findings as rule inputs: what a correct form sends.</param>
internal sealed record PracticeCase(string Id, string Token, int Age, string AgeUnit, string Sex, string Story, string[] Found, JsonObject Inputs);

/// <summary>A reading or finding entered differently from the case.</summary>
internal sealed record PracticeDifference(string Field, string? Given, string? Entered);

internal static class PracticeCases
{
    /// <summary>°F is stored as °C to two decimals; a tenth of a degree either way is the same reading.</summary>
    private const decimal TemperatureTolerance = 0.1m;

    private static readonly string[] Ticked = ["complaints", "injuries", "mechanism"];

    public static IReadOnlyList<PracticeCase> All { get; } = Load();

    /// <summary>
    /// Every input of the case that the form sent differently, in the case's order. An item ticked beyond the case counts too:
    /// it can change the zone. Inputs the case does not mention (a note, the temperature unit) are left alone.
    /// </summary>
    public static IReadOnlyList<PracticeDifference> Differences(PracticeCase practice, JsonObject entered)
    {
        var differences = new List<PracticeDifference>();
        foreach (var (field, given) in practice.Inputs)
        {
            if (Ticked.Contains(field))
            {
                var (expected, ticked) = (Items(given), Items(entered[field]));
                differences.AddRange(expected.Except(ticked).Select(item => new PracticeDifference(field, item, null)));
                differences.AddRange(ticked.Except(expected).Select(item => new PracticeDifference(field, null, item)));
            }
            else if (!Same(field, given, entered[field]))
            {
                differences.Add(new PracticeDifference(field, given?.ToString(), entered[field]?.ToString()));
            }
        }

        return differences;
    }

    private static bool Same(string field, JsonNode? given, JsonNode? entered) =>
        Number(given) is { } a && Number(entered) is { } b
            ? Math.Abs(a - b) <= (field == "temperatureC" ? TemperatureTolerance : 0)
            : JsonNode.DeepEquals(given, entered);

    private static decimal? Number(JsonNode? node) =>
        node?.GetValueKind() == JsonValueKind.Number && decimal.TryParse(node.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string[] Items(JsonNode? node) =>
        node is JsonArray items ? [.. items.Where(i => i?.GetValueKind() == JsonValueKind.String).Select(i => i!.GetValue<string>()).Distinct()] : [];

    private static List<PracticeCase> Load()
    {
        using var stream = typeof(PracticeCases).Assembly.GetManifestResourceStream("TriageHub.PracticeCases.json")!;
        return JsonSerializer.Deserialize<List<PracticeCase>>(stream, JsonSerializerOptions.Web)!;
    }
}
