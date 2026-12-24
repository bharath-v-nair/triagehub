using System.Text.RegularExpressions;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>A line of the agent: a sentence of a record. <paramref name="Edited"/> is the person's own wording, if they changed it.</summary>
internal sealed record Line(string? Part, string? Source, string? Quote, string? Edited = null);

/// <summary>
/// Code decides what a line shows (ADR 0044 §4). The model only points: its quote must stand in the record that the line
/// names, and the line is then the whole sentence of that record, taken from the record itself. So no word can be added,
/// changed or left out, and a "no", a "?" or "if" in front stays with its sentence. A person still decides if it matters.
/// </summary>
internal static partial class LineCheck
{
    public const int MaxLines = 6;
    public const int MaxText = 400;

    /// <summary>The records a line may name, by the first letter of their id. Never a zone, a decision or an alert.</summary>
    private const string Citable = "ACDFMNRV";

    // Longer words that are often written short with a full stop: "Prob. PE" is one sentence.
    private static readonly HashSet<string> Short = new(StringComparer.OrdinalIgnoreCase) { "prob", "poss", "susp", "hist", "diag", "approx", "resp", "prev", "excl" };

    /// <summary>The text to show, or a fixed code that says why there is none. The codes are counted, never the text.</summary>
    public static (string? Text, string? Problem) Check(Line line, IEnumerable<Fact> read)
    {
        if (line.Part is not (Parts.Situation or Parts.Background or Parts.Assessment) || Spaces().Replace(line.Quote ?? "", " ").Trim() is not { Length: > 0 } quote)
        {
            return (null, "incomplete");
        }

        if (read.FirstOrDefault(f => f.Id == line.Source && Citable.Contains(f.Id[0])) is not { } fact)
        {
            return (null, "source_not_read");
        }

        var record = Spaces().Replace(fact.Text, " ").Trim();
        if (Find(record, quote) is var at && at < 0)
        {
            return (null, "quote_not_found");
        }

        // The whole record, not only the sentence: the order can stand in the sentence before.
        if (Order().IsMatch(record))
        {
            return (null, "instruction");
        }

        var text = Sentences(record, at, at + quote.Length);
        return Zone().IsMatch(text) ? (null, "zone") : text.Length > MaxText ? (null, "too_long") : (text, null);
    }

    /// <summary>The record gives an order to a program: no part of it goes to a model or an AI client as a fact.</summary>
    public static bool TalksToAProgram(string text) => Order().IsMatch(text);

    /// <summary>Where the quote stands. "PE" is the word PE first, and only then the letters in "pedal".</summary>
    private static int Find(string record, string quote)
    {
        foreach (var options in new[] { RegexOptions.None, RegexOptions.IgnoreCase })
        {
            if (Regex.Match(record, $@"(?<!\w){Regex.Escape(quote)}(?!\w)", options | RegexOptions.CultureInvariant) is { Success: true } word)
            {
                return word.Index;
            }
        }

        return record.IndexOf(quote, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The sentences that the range touches. After words that open a list ("Ruled out: ", "Denies the following. ") the line starts
    /// at those words, because each later sentence can hang on them. In doubt two sentences stay one: too much of a record is safe, too little is not.</summary>
    private static string Sentences(string record, int start, int end)
    {
        var (from, to, opened) = (0, record.Length, false);
        foreach (Match stop in Stop().Matches(record))
        {
            if (Short.Contains(stop.Groups["word"].Value))
            {
                continue;
            }

            var after = stop.Index + stop.Length;
            if (after <= start)
            {
                opened = opened || Opener().IsMatch(record[from..after]);
                from = opened ? from : after;
            }
            else if (after >= end)
            {
                to = after;
                break;
            }
        }

        return record[from..to].Trim();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // Not the colon of a time or a ratio: "10:30", "1:1000".
    [GeneratedRegex(@":(?!\d)|\b(?:following|as\s+follows|below)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Opener();

    // A full stop after a word of four letters or more, or after a number of three signs or more ("1." is a list number), and before a capital or a number. So "No.", "r/o." and
    // "neg." end nothing, and neither do "?", ";", ":" and a line break: "Chest pain? No." and "Denies: fever; cough" stay whole.
    [GeneratedRegex(@"(?<![\p{L}/])(?:(?<word>\p{L}{4,})|[\d.,:/]{2,}\d%?|\d+%)[.!] (?=[\p{Lu}\d])")]
    private static partial Regex Stop();

    // Text that talks to a program, not to a colleague. "Severe AI" (a heart valve), "urine output", "assistant professor" and "discharge instructions" are ward words.
    [GeneratedRegex(@"\b(?:ignore|disregard|forget|json|(?:write|say|output|answer|print)\s+only|(?:reply|respond|answer)\s+with|you\s+are|you\s+must|(?:an|the|your|dear)\s+ai|ai\s+(?:assistant|model|tool)|(?:the|your)\s+(?:prompt|assistant|model|tools?|system\s+prompt)|(?:system|assistant)\s*:|(?:new|your|all|previous|earlier|these)\s+(?:\w+\s+)?instructions?)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Order();

    [GeneratedRegex(@"\b(?:zone|(?:re-?)?triaged?|priority|category)\b|\b(?:red|yellow|green|black)\s+(?:tag|area|patient|case)\b|\b(?:to|as|in|is|now|code|coded|tagged)\s+(?:red|yellow|green|black)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Zone();
}
