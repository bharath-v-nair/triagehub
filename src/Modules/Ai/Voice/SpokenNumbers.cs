using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TriageHub.Modules.Ai.Voice;

/// <summary>A word, a sign or a number of a transcript, with its place in the text.</summary>
/// <param name="Text">Lower case, with the different ways to write one Malayalam letter made equal.</param>
/// <param name="Value">Set for a number, written in digits or in words.</param>
internal sealed record Spoken(int Start, int End, string Text, decimal? Value = null)
{
    public bool IsWord => Value is null && char.IsLetterOrDigit(Text[0]);
}

/// <summary>
/// Reads the numbers of a transcript in code (ADR 0048): digits, English words the way staff say them ("one twenty",
/// "nine eight", "ninety eight point six") and Malayalam words ("തൊണ്ണൂറ്റെട്ട്"). Words that make no clear number stay
/// apart, and the reader above refuses two numbers beside each other.
/// </summary>
internal static partial class SpokenNumbers
{
    private enum Kind
    {
        Zero,
        Unit,
        Teen,
        Tens,
        Hundred,

        /// <summary>A Malayalam form that another number follows: "നൂറ്റി" (a hundred and ...).</summary>
        Stem,
        Whole,
    }

    private static readonly Dictionary<string, (int Value, Kind Kind)> Words = Build();

    public static List<Spoken> Read(string transcript)
    {
        var tokens = Token().Matches(transcript).Select(m => new Spoken(m.Index, m.Index + m.Length, Same(m.Value))).Where(t => t.Text.Length > 0).ToList();
        var result = new List<Spoken>();
        for (var i = 0; i < tokens.Count;)
        {
            var (value, used) = NumberAt(tokens, i);
            if (value is null)
            {
                result.Add(tokens[i++]);
                continue;
            }

            var end = i + used;
            // "98 point 6", "ninety eight point six": one digit word, or the digits as written.
            if (value == decimal.Truncate(value.Value) && end + 1 < tokens.Count && tokens[end].Text is "point" or "പോയിന്റ്" or "പോയിൻ്റ്"
                && Digit(tokens[end + 1].Text) is { } tenth)
            {
                value += tenth / 10m;
                end += 2;
            }

            result.Add(new Spoken(tokens[i].Start, tokens[end - 1].End, "#", value));
            i = end;
        }

        return result;
    }

    /// <summary>Lower case, one form for each letter, no invisible joiners.</summary>
    public static string Same(string text) => char.IsSurrogate(text[0]) ? text : text.Normalize(NormalizationForm.FormC).ToLowerInvariant()
        .Replace('\u2019', '\'').Replace("ന്\u200d", "ൻ", StringComparison.Ordinal).Replace("ര്\u200d", "ർ", StringComparison.Ordinal)
        .Replace("ല്\u200d", "ൽ", StringComparison.Ordinal).Replace("ള്\u200d", "ൾ", StringComparison.Ordinal)
        .Replace("ണ്\u200d", "ൺ", StringComparison.Ordinal).Replace("\u200d", "", StringComparison.Ordinal).Replace("\u200c", "", StringComparison.Ordinal);

    private static (decimal? Value, int Used) NumberAt(List<Spoken> tokens, int i)
    {
        if (char.IsDigit(tokens[i].Text[0]))
        {
            var written = string.Concat(tokens[i].Text.Select(c => char.IsDigit(c) ? ((int)char.GetNumericValue(c)).ToString(CultureInfo.InvariantCulture) : "."));
            return written.Length <= 6 && decimal.TryParse(written, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var digits) ? (digits, 1) : (null, 1);
        }

        (int Value, Kind Kind)? At(int k) => i + k < tokens.Count && Words.TryGetValue(tokens[i + k].Text, out var word) ? word : null;
        if (At(0) is not { } first)
        {
            return (null, 1);
        }

        switch (first.Kind)
        {
            case Kind.Stem:
                var (rest, used) = i + 1 < tokens.Count && !char.IsDigit(tokens[i + 1].Text[0]) ? NumberAt(tokens, i + 1) : (null, 0);
                return rest is { } r && r < (first.Value % 100 == 0 ? 100 : 10) ? (first.Value + r, used + 1) : (null, 1);
            case Kind.Hundred:
                return Hundreds(1, 1);
            case Kind.Unit when At(1) is { Kind: Kind.Hundred }:
                return Hundreds(first.Value, 2);
            case Kind.Unit when At(1) is { Kind: Kind.Teen } teen: // "one ten" = 110
                return ((first.Value * 100) + teen.Value, 2);
            case Kind.Unit when At(1) is { Kind: Kind.Tens }: // "one twenty eight" = 128
                var (tens, tensUsed) = BelowHundred(1);
                return ((first.Value * 100) + tens, 1 + tensUsed);
            case Kind.Unit when At(1) is { Kind: Kind.Unit or Kind.Zero } second: // "nine eight", "one zero five"
                return At(2) is { Kind: Kind.Unit or Kind.Zero } third ? ((first.Value * 100) + (second.Value * 10) + third.Value, 3) : ((first.Value * 10) + second.Value, 2);
            case Kind.Unit or Kind.Teen or Kind.Tens:
                return BelowHundred(0);
            default:
                return (first.Value, 1);
        }

        (decimal, int) BelowHundred(int k)
        {
            var word = At(k)!.Value;
            return word.Kind == Kind.Tens && At(k + 1) is { Kind: Kind.Unit } unit ? (word.Value + unit.Value, 2) : (word.Value, 1);
        }

        (decimal?, int) Hundreds(int count, int k)
        {
            var skip = i + k < tokens.Count && tokens[i + k].Text == "and" ? 1 : 0;
            if (At(k + skip) is { Kind: Kind.Unit or Kind.Teen or Kind.Tens })
            {
                var (below, belowUsed) = BelowHundred(k + skip);
                return ((count * 100) + below, k + skip + belowUsed);
            }

            return (count * 100, k);
        }
    }

    private static int? Digit(string text) => text.Length == 1 && char.IsDigit(text[0]) ? (int)char.GetNumericValue(text[0])
        : Words.TryGetValue(text, out var word) && word.Kind is Kind.Unit or Kind.Zero && word.Value < 10 ? word.Value : null;

    private static Dictionary<string, (int, Kind)> Build()
    {
        var words = new Dictionary<string, (int, Kind)>(StringComparer.Ordinal);
        void Add(string text, int value, Kind kind)
        {
            words[Same(text)] = (value, kind);
            if (text.EndsWith('്'))
            {
                words[Same(text[..^1] + "ു")] = (value, kind);   // "നൂറു"
                words[Same(text[..^1] + "ാണ്")] = (value, kind); // "... ആണ്" ("is") joined to the number
            }
        }

        foreach (var (list, start, step, kind) in new[]
        {
            ("one two three four five six seven eight nine", 1, 1, Kind.Unit),
            ("ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen", 10, 1, Kind.Teen),
            ("twenty thirty forty fifty sixty seventy eighty ninety", 20, 10, Kind.Tens),
        })
        {
            foreach (var (word, n) in list.Split(' ').Select((w, n) => (w, n)))
            {
                Add(word, start + (n * step), kind);
            }
        }

        Add("zero", 0, Kind.Zero);
        Add("oh", 0, Kind.Zero);
        Add("hundred", 100, Kind.Hundred);

        string[] units = ["ഒന്ന്", "രണ്ട്", "മൂന്ന്", "നാല്", "അഞ്ച്", "ആറ്", "ഏഴ്", "എട്ട്", "ഒമ്പത്|ഒൻപത്"];
        string[] teens = ["പത്ത്", "പതിനൊന്ന്", "പന്ത്രണ്ട്", "പതിമൂന്ന്", "പതിനാല്", "പതിനഞ്ച്", "പതിനാറ്", "പതിനേഴ്", "പതിനെട്ട്", "പത്തൊമ്പത്|പത്തൊൻപത്"];
        string[] tens = ["ഇരുപത്", "മുപ്പത്", "നാല്പത്|നാൽപത്|നാൽപ്പത്", "അമ്പത്|അൻപത്", "അറുപത്", "എഴുപത്", "എൺപത്|എണ്പത്", "തൊണ്ണൂറ്"];
        string[] hundreds = ["നൂറ്", "ഇരുനൂറ്|ഇരുന്നൂറ്", "മുന്നൂറ്", "നാനൂറ്", "അഞ്ഞൂറ്", "അറുനൂറ്|അറുന്നൂറ്", "എഴുനൂറ്|എഴുന്നൂറ്", "എണ്ണൂറ്"];
        var below = new List<(string Text, int Value)>();
        below.AddRange(units.SelectMany((u, n) => u.Split('|').Select(t => (t, n + 1))));
        below.AddRange(teens.SelectMany((u, n) => u.Split('|').Select(t => (t, n + 10))));
        foreach (var (text, value) in tens.SelectMany((t, n) => t.Split('|').Select(x => (x, (n + 2) * 10))).ToList())
        {
            below.Add((text, value));
            // ഇരുപത് → ഇരുപത്തി..., തൊണ്ണൂറ് → തൊണ്ണൂറ്റി...
            var stem = text + (value == 90 ? "റി" : "തി");
            Add(stem, value, Kind.Stem);
            below.AddRange(units.SelectMany((u, n) => u.Split('|').SelectMany(t => Join(stem, t)).Select(t => (t, value + n + 1))));
        }

        foreach (var (text, value) in below)
        {
            Add(text, value, value < 10 ? Kind.Unit : Kind.Whole);
        }

        foreach (var (text, value) in hundreds.SelectMany((h, n) => h.Split('|').Select(x => (x, (n + 1) * 100))))
        {
            Add(text, value, Kind.Whole);
            Add(text + "റി", value, Kind.Stem);
            foreach (var (small, n) in below)
            {
                foreach (var joined in Join(text + "റി", small))
                {
                    Add(joined, value + n, Kind.Whole);
                }
            }
        }

        return words;
    }

    /// <summary>
    /// Joins a stem and a number the ways that people write them: with a vowel at the start, "ഇരുപത്തി" + "എട്ട്" gives
    /// "ഇരുപത്തിയെട്ട്" or "ഇരുപത്തെട്ട്"; with a consonant, "നൂറ്റി" + "പത്ത്" gives "നൂറ്റിപത്ത്" or "നൂറ്റിപ്പത്ത്".
    /// </summary>
    private static IEnumerable<string> Join(string stem, string next)
    {
        const string vowels = "അആഇഈഉഊഎഏഐഒഓഔ";
        string[] signs = ["", "ാ", "ി", "ീ", "ു", "ൂ", "െ", "േ", "ൈ", "ൊ", "ോ", "ൌ"];
        var at = vowels.IndexOf(next[0], StringComparison.Ordinal);
        return at < 0
            ? [stem + next, $"{stem}{next[0]}്{next}"]
            : [stem + "യ" + signs[at] + next[1..], stem[..^1] + signs[at] + next[1..], stem + next];
    }

    [GeneratedRegex(@"\d+(?:\.\d+)?|\p{L}[\p{L}\p{M}\d\u200c\u200d'\u2019]*|[\uD800-\uDBFF][\uDC00-\uDFFF]|\S")]
    private static partial Regex Token();
}
