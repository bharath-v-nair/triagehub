using System.Text.Json.Nodes;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Handover.Internal;

/// <param name="Id">Its name in the suggestion ledger (<c>line1</c>), to say later if the person kept, edited or removed it.</param>
/// <param name="Quote">Whole sentences, taken from the record.</param>
internal sealed record ShownLine(string Id, string Part, string Source, string Quote);

/// <param name="Outcome"><c>lines</c>, <c>nothing_to_read</c>, <c>off</c>, <c>over_budget</c> or <c>unavailable</c>.</param>
/// <param name="Removed">Lines that the check refused, by reason: the screen says how many.</param>
internal sealed record PatientLines(Guid? CallId, string Outcome, IReadOnlyList<ShownLine> Lines, IReadOnlyList<string> Removed, IReadOnlyList<string> Read, int Steps);

/// <summary>
/// One agent run for one patient (ADR 0044 §2). The patient is fixed here: a tool takes no argument and returns only this
/// patient's facts, without name, token, zone or time. What comes back is checked line by line against what was read.
/// </summary>
internal sealed class HandoverLines(IAiGateway gateway)
{
    private static readonly (string Tool, string Ids)[] Tools = [("triage_notes", "CARFV"), ("doctor_notes", "ND"), ("treatments", "M")];

    public async Task<PatientLines> WriteAsync(IReadOnlyList<Fact> facts, KnownIdentifiers identifiers, AiCaller caller, CancellationToken cancel)
    {
        var offered = Tools.Select(t => (t.Tool, Facts: facts.Where(f => t.Ids.Contains(f.Id[0])).OrderBy(f => t.Ids.IndexOf(f.Id[0])).ToList())).ToList();
        // Ticks and measurements are on the sheet already; only free text is worth a model call.
        if (!offered.Any(t => t.Facts.Any(f => f.FreeText)))
        {
            return new PatientLines(null, "nothing_to_read", [], [], [], 0);
        }

        var run = await gateway.RunAgentAsync(
            new AiAgentRequest(AiFeatures.ShiftHandover, "Entries: " + string.Join(", ", offered.Select(t => $"{t.Tool} {t.Facts.Count}")) + ".", caller, identifiers,
                [.. offered.Where(t => t.Facts.Count > 0).Select(t => new AiReadTool(t.Tool, _ => Task.FromResult(string.Join('\n', t.Facts.Select(f => Record(f, t.Facts))))))]),
            cancel);
        if (run.Answer.Fields is not { } fields)
        {
            var outcome = run.Answer.Outcome switch { AiOutcome.Off => "off", AiOutcome.OverBudget => "over_budget", _ => "unavailable" };
            return new PatientLines(run.Answer.CallId, outcome, [], [], run.ToolsRead, run.Steps);
        }

        var read = offered.Where(t => run.ToolsRead.Contains(t.Tool)).SelectMany(t => t.Facts).ToList();
        var (shown, removed) = (new List<ShownLine>(), new List<string>());
        foreach (var (id, node) in fields)
        {
            var line = new Line(Text(node, "part"), Text(node, "source"), Text(node, "quote"));
            var (text, problem) = LineCheck.Check(line, read);
            if (text is null)
            {
                removed.Add(problem!);
            }
            else if (!shown.Any(s => s.Source == line.Source && s.Quote.Contains(text, StringComparison.Ordinal))) // two quotes can lead to one sentence
            {
                shown.Add(new ShownLine(id, line.Part!, line.Source!, text));
            }
        }

        return new PatientLines(run.Answer.CallId, "lines", shown, removed, run.ToolsRead, run.Steps);
    }

    // An earlier note or remark says so: what it describes may have passed. An allergy and a treatment never pass.
    private static string Record(Fact fact, IReadOnlyList<Fact> all) =>
        $"{fact.Id} | {fact.Label}{(fact.Id[0] is 'N' or 'R' && all.Any(f => f.Id[0] == fact.Id[0] && f.At > fact.At) ? " (older)" : "")} | {fact.Text}";

    private static string? Text(JsonNode? node, string key) => node?[key]?.GetValue<string>();
}
