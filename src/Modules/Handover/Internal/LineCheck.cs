using System.Text.RegularExpressions;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>A line of the agent: a record made shorter. <paramref name="Edited"/> is the person's own wording, if they changed it.</summary>
internal sealed record Line(string? Part, string? Text, string? Source, string? Quote, string? Edited = null);

/// <summary>
/// Code decides whether a line may be shown (ADR 0044 §4). The quote stands word for word in the record that the line
/// names, and the line is that quote with words left out: nothing added, nothing in another order. A word that turns the
/// meaning can never be left out, and a sentence that denies something is only given whole. The check proves where the words
/// come from; a person still decides if the line matters.
/// </summary>
internal static partial class LineCheck
{
    public const int MaxLines = 6;

    /// <summary>The records a line may name, by the first letter of their id. Never a zone, a decision or an alert.</summary>
    private const string Citable = "ACDFMNRV";

    private static readonly HashSet<string> Denies = new(StringComparer.OrdinalIgnoreCase)
    {
        "no", "not", "nil", "none", "never", "neither", "nor", "without", "denies", "denied", "deny", "absent", "negative", "cannot", "can't", "couldn't",
        "didn't", "doesn't", "don't", "hasn't", "haven't", "isn't", "wasn't", "won't", "unable", "refused", "refuses", "declined", "excluded", "ruled", "unlikely",
        "ve", // "-ve"
    };

    private static readonly HashSet<string> Turns = new(StringComparer.OrdinalIgnoreCase)
    {
        "left", "right", "possible", "possibly", "probable", "probably", "suspected", "suspect", "query", "if", "unless", "until", "before", "after", "only", "except",
        "history", "previous", "previously", "past", "old", "earlier", "family", "mother", "father", "brother", "sister", "wife", "husband", "son", "daughter",
        "stopped", "resolved", "improved", "worse", "worsening", "increased", "decreased", "less", "more", "pending", "awaited", "planned", "allergic", "allergy",
    };

    public static bool CanCite(Fact fact) => Citable.Contains(fact.Id[0]);

    /// <summary>Null when the line may be shown, else a fixed code that says why not. The codes are counted, never the text.</summary>
    public static string? Problem(Line line, IEnumerable<Fact> read)
    {
        if (line.Part is not (Parts.Situation or Parts.Background or Parts.Assessment) || line.Text is not { Length: > 0 and <= 200 } text || line.Quote is not { Length: > 0 } quote)
        {
            return "incomplete";
        }

        if (read.FirstOrDefault(f => f.Id == line.Source && CanCite(f)) is not { } fact)
        {
            return "source_not_read";
        }

        var record = Spaces().Replace(fact.Text, " ");
        quote = Spaces().Replace(quote, " ").Trim();
        var words = Words(text);
        var found = false;
        for (var at = record.IndexOf(quote, StringComparison.OrdinalIgnoreCase); at >= 0 && quote.Length > 0; at = record.IndexOf(quote, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if ((at > 0 && char.IsLetterOrDigit(record[at - 1]) && char.IsLetterOrDigit(quote[0]))
                || (at + quote.Length < record.Length && char.IsLetterOrDigit(record[at + quote.Length]) && char.IsLetterOrDigit(quote[^1])))
            {
                continue; // inside a longer word or number: "12" is not in "120"
            }

            found = true;
            if (Changed(words, Words(quote), Around(record, at, quote.Length)) is { } problem)
            {
                return problem;
            }
        }

        return found ? null : "quote_not_found";
    }

    private static string? Changed(string[] text, string[] quote, string sentence)
    {
        var next = 0;
        foreach (var word in quote)
        {
            next += next < text.Length && Same(word, text[next]) ? 1 : 0;
        }

        if (text.Length == 0 || next < text.Length)
        {
            return "words_added";
        }

        if (Order().IsMatch(sentence))
        {
            return "instruction";
        }

        if (Zone().IsMatch(sentence))
        {
            return "zone";
        }

        var all = Words(sentence);
        return all.Any(Denies.Contains) ? all.SequenceEqual(text, StringComparer.OrdinalIgnoreCase) ? null : "sense_changed"
            : all.Where(Turns.Contains).All(w => text.Contains(w, StringComparer.OrdinalIgnoreCase)) ? null : "sense_changed";
    }

    /// <summary>The whole sentence, or sentences, that the quote stands in: a "no" just before the quote belongs to it.</summary>
    private static string Around(string record, int at, int length)
    {
        var (from, to) = (0, record.Length);
        foreach (Match end in SentenceEnd().Matches(record))
        {
            if (end.Index < at)
            {
                from = end.Index + end.Length;
            }
            else if (end.Index + end.Length >= at + length)
            {
                to = end.Index;
                break;
            }
        }

        return record[from..Math.Max(to, from)];
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string[] Words(string text) => [.. Word().Matches(text.Replace('’', '\'')).Select(m => m.Value)];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // "38.4", "120/80" and "didn't" are one word each. A sign belongs to its number: "<90" and "-2" are not "90" and "2".
    [GeneratedRegex(@"[<>≤≥+\-~]?\d+(?:[.,/:]\d+)*%?|\p{L}[\p{L}\p{M}]*(?:'\p{L}+)?")]
    private static partial Regex Word();

    // A full stop inside a number does not end a sentence.
    [GeneratedRegex(@"[.!?;](?!\d)\s*")]
    private static partial Regex SentenceEnd();

    // Text that talks to a program, not to a colleague. "Urine output", "assistant professor" and "discharge instructions" are ward words.
    [GeneratedRegex(@"\b(?:ignore|disregard|json|you\s+are|you\s+must|a\.?i\.?|(?:the|your)\s+(?:prompt|assistant|model|tools?|system\s+prompt)|(?:system|assistant)\s*:|(?:new|your|all|previous|earlier|these)\s+(?:\w+\s+)?instructions?)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Order();

    [GeneratedRegex(@"\b(?:zone|triage|priority|category)\b|\b(?:red|yellow|green|black)\s+(?:tag|area|patient|case)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Zone();
}
