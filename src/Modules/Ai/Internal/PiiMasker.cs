using System.Text.RegularExpressions;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>
/// Replaces identifiers with placeholders before any model call and puts them back after (ADR 0029, AI charter rule 4).
/// Two layers: the values the caller knows (the patient's name, phone, UHID), then shapes found in free text (phones,
/// e-mail, Aadhaar-like numbers, UHID-like codes, names after a title or "my name is"). Vital signs and times never match.
/// The map lives only in the returned <see cref="MaskedText"/>, so unmasking works for this call and no other.
/// </summary>
internal static partial class PiiMasker
{
    private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "is", "was", "has", "had", "with", "and", "from", "who", "aged", "age", "came", "brought", "complains", "says", "said",
        "back", "again", "the", "a", "an", "of", "on", "in", "at", "to", "for", "by", "years", "yrs", "male", "female", "pulse",
        "bp", "sats", "spo2", "temp", "temperature", "rr", "gcs", "grbs", "heart", "rate", "pain", "saturation", "sugar", "alert", "oxygen", "respiratory", "blood", "since", "not", "no",
        // Protocol questions ("can a patient stay…", "a patient in red…"): words no one is named.
        "stay", "stays", "stayed", "wait", "waits", "waiting", "waited", "should", "must", "can", "needs", "need", "gets", "goes", "arrives",
        "arrived", "leaves", "are", "does", "do", "be", "been", "seen", "after", "before", "when", "if", "or", "that", "which", "lowered",
        "moved", "shifted",
    };

    // After "patient" only ("a patient Green on arrival"): after a title they are surnames ("Mr Green") and are masked.
    private static readonly HashSet<string> ZoneWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "zone", "category", "colour", "color", "red", "yellow", "green", "black", "orange", "token",
    };

    private static readonly Dictionary<string, char> DigitWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = '0',
        ["oh"] = '0',
        ["one"] = '1',
        ["two"] = '2',
        ["three"] = '3',
        ["four"] = '4',
        ["five"] = '5',
        ["six"] = '6',
        ["seven"] = '7',
        ["eight"] = '8',
        ["nine"] = '9',
    };

    public static MaskedText Mask(string text, KnownIdentifiers known) => new Run(known).Mask(text);

    /// <summary>One map for several texts of one agent run: the same name has the same placeholder in all of them.</summary>
    internal sealed class Run(KnownIdentifiers known)
    {
        private readonly PlaceholderMap _map = new();

        public MaskedText Mask(string text) => PiiMasker.Mask(text, known, _map);
    }

    private static MaskedText Mask(string text, KnownIdentifiers known, PlaceholderMap map)
    {
        // Longest first, so "Ravi Planted" wins over its part "Ravi". Never inside a placeholder ("Name" in "[NAME_1]").
        foreach (var name in NameVariants(known.Names).OrderByDescending(n => n.Length))
        {
            text = Regex.Replace(text, $@"(?<![\p{{L}}\d_\[]){Regex.Escape(name)}(?![\p{{L}}\d_\]])", _ => map.For("NAME", name), RegexOptions.IgnoreCase);
        }

        foreach (var uhid in known.Uhids.Where(u => !string.IsNullOrWhiteSpace(u)))
        {
            // A queue token is a number such as 108, and so is a blood pressure: a short number is an identifier only after a word that says so.
            var id = uhid.Trim();
            var before = id.Length <= 4 && id.All(char.IsAsciiDigit) ? @"(?<=\b(?:token|tkn|queue|uhid)\b[\s:#.\-]*(?:(?:no|number|is)\b[\s:#.\-]*)?)" : @"(?<![\p{L}\d])";
            text = Regex.Replace(text, $@"{before}{Regex.Escape(id)}(?![\p{{L}}\d])", _ => map.For("UHID", id), RegexOptions.IgnoreCase);
        }

        // A known phone in any spacing ("98470 00111", "0471-2345678"); unknown numbers are found by shape below.
        foreach (var digits in known.Phones.Select(Digits).Where(d => d.Length >= 6).Distinct())
        {
            var spaced = string.Join(@"[\s\-.()]{0,2}", digits.Select(c => c.ToString()));
            text = Regex.Replace(text, $@"(?<!\d){spaced}(?!\d)", m => map.For("PHONE", m.Value, Last10(digits)));
        }

        text = Email().Replace(text, m => map.For("EMAIL", m.Value));
        text = DigitRun().Replace(text, m => MaskPhoneIn(m.Value, map));
        text = SpokenDigits().Replace(text, m => map.For("PHONE", m.Value, SpokenToDigits(m.Value)));
        text = AadhaarLike().Replace(text, m => map.For("ID", m.Value));
        text = UhidLike().Replace(text, m => map.For("UHID", m.Value));
        text = LeadName().Replace(text, m => NamePart(m.Groups["name"].Value, m.Groups["lead"].Value) is { Length: > 0 } name
            ? m.Groups["lead"].Value + map.For("NAME", name) + m.Groups["name"].Value[name.Length..]
            : m.Value);
        return new MaskedText(text, map.Placeholders);
    }

    /// <summary>
    /// Indian mobile (10 digits from 6-9, with an optional 91 or 0 in front) or landline (0 + STD code + number, 10-11 digits),
    /// whatever the separators. A run of vital signs read out ("140 90 112 24") rarely forms one; when it does, the value is
    /// masked and the nurse types it: fail safe.
    /// </summary>
    private static bool IsPhone(string digits) => digits.Length switch
    {
        10 => digits[0] is >= '6' and <= '9' || digits[0] == '0',
        11 => digits[0] == '0',
        12 => digits.StartsWith("91", StringComparison.Ordinal) && digits[2] is >= '6' and <= '9',
        _ => false,
    };

    /// <summary>
    /// A run may hold a phone and a neighbouring number ("9847012345 98"): mask the longest phone at its start or its end,
    /// keep the rest.
    /// </summary>
    private static string MaskPhoneIn(string run, PlaceholderMap map)
    {
        var digitAt = run.Select((c, i) => (c, i)).Where(x => char.IsAsciiDigit(x.c)).Select(x => x.i).ToArray();
        var all = Digits(run);
        foreach (var k in new[] { 12, 11, 10 }.Where(k => k <= all.Length))
        {
            if (IsPhone(all[..k]))
            {
                var cut = digitAt[k - 1] + 1;
                return map.For("PHONE", run[..cut], Last10(all[..k])) + run[cut..];
            }

            if (IsPhone(all[^k..]))
            {
                var from = digitAt[^k];
                var lead = from > 0 && run[from - 1] is '+' or '(' ? from - 1 : from;
                return run[..lead] + map.For("PHONE", run[lead..], Last10(all[^k..]));
            }
        }

        return run;
    }

    /// <summary>The words after a title or lead phrase, up to the first word that is clearly not a name.</summary>
    private static string NamePart(string words, string lead)
    {
        var afterPatient = lead.TrimEnd().EndsWith("patient", StringComparison.OrdinalIgnoreCase);
        var kept = words.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .TakeWhile(w => !NotNames.Contains(w) && !(afterPatient && ZoneWords.Contains(w))).ToList();
        return kept.Count == 0 ? "" : words[..(words.IndexOf(kept[^1], StringComparison.Ordinal) + kept[^1].Length)];
    }

    private static string SpokenToDigits(string words) => new([.. Regex.Split(words, @"[\s,-]+").Where(DigitWords.ContainsKey).Select(w => DigitWords[w])]);

    /// <summary>The full name and each part of three letters or more ("Lakshmi Amma" → also "Lakshmi", "Amma").</summary>
    private static IEnumerable<string> NameVariants(IEnumerable<string> names) => names
        .Where(n => !string.IsNullOrWhiteSpace(n))
        .SelectMany(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.Length >= 3).Prepend(n.Trim()))
        .Distinct(StringComparer.OrdinalIgnoreCase);

    private static string Canonical(string value) => value.ToLowerInvariant();

    private static string Digits(string value) => new([.. value.Where(char.IsAsciiDigit)]);

    private static string Last10(string digits) => digits.Length > 10 ? digits[^10..] : digits;

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    // Digits with single separators between them ("+91 984 700 0111", "(98470)00111", "0471-2345678"); IsPhone decides.
    [GeneratedRegex(@"(?<![\w\[.])\+?\(?\d(?:[\s\-.()]{0,2}\d){9,11}(?![\w])")]
    private static partial Regex DigitRun();

    // Eight or more digit words in a row ("nine eight four seven ..."): speech-to-text output for a phone or an ID.
    [GeneratedRegex(@"\b(?:(?:zero|oh|one|two|three|four|five|six|seven|eight|nine)\b[\s,-]*){8,}", RegexOptions.IgnoreCase)]
    private static partial Regex SpokenDigits();

    [GeneratedRegex(@"(?<!\d)\d{4}[\s-]?\d{4}[\s-]?\d{4}(?!\d)")]
    private static partial Regex AadhaarLike();

    // A code with letters and at least four digits, six or more characters: "S07-2026-004512". "SpO2", "GCS15", "BP140-90",
    // "HR-1120" do not match: a vital-sign prefix is never a code.
    [GeneratedRegex(@"(?<![\w\[-])(?!(?:BP|HR|PR|RR|SPO2|GRBS|GCS|RBS|TEMP|T)-?\d)(?=[A-Za-z0-9-]*\d(?:-?\d){3})(?=[A-Za-z0-9-]*[A-Za-z])[A-Za-z0-9][A-Za-z0-9-]{5,39}(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex UhidLike();

    // A title or a lead phrase, then up to three words; NamePart keeps the words before the first non-name word.
    [GeneratedRegex(@"(?<lead>\b(?:(?:Mr|Mrs|Ms|Miss|Smt|Sri|Shri|Kumari|Master|Baby|Dr)\.?|(?:my\s+|his\s+|her\s+|the\s+)?name\s+is|named|called|patient|[sdwc]/o|(?:son|daughter|wife|husband)\s+of)\s+)(?<name>[\p{L}'-]+(?:\s+[\p{L}'-]+){0,2})", RegexOptions.IgnoreCase)]
    private static partial Regex LeadName();

    private sealed class PlaceholderMap
    {
        private readonly Dictionary<(string Kind, string Key), string> _byValue = [];
        private readonly Dictionary<string, int> _counts = [];

        public Dictionary<string, string> Placeholders { get; } = new(StringComparer.Ordinal);

        public string For(string kind, string original, string? key = null)
        {
            key ??= Canonical(original);
            if (_byValue.TryGetValue((kind, key), out var existing))
            {
                return existing;
            }

            var n = _counts[kind] = _counts.GetValueOrDefault(kind) + 1;
            var placeholder = $"[{kind}_{n}]";
            _byValue[(kind, key)] = placeholder;
            Placeholders[placeholder] = original;
            return placeholder;
        }
    }
}

/// <summary>Masked text and the placeholders it holds; <see cref="Unmask"/> knows only this call's placeholders.</summary>
internal sealed partial class MaskedText(string text, IReadOnlyDictionary<string, string> placeholders)
{
    public string Text { get; } = text;

    public IReadOnlyDictionary<string, string> Placeholders { get; } = placeholders;

    public string Unmask(string value) => Placeholders.Count == 0
        ? value
        : Placeholder().Replace(value, m => Placeholders.TryGetValue(m.Value, out var original) ? original : m.Value);

    [GeneratedRegex(@"\[(?:NAME|PHONE|EMAIL|ID|UHID)_\d+\]")]
    private static partial Regex Placeholder();
}
