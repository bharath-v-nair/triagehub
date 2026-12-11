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
    public static MaskedText Mask(string text, KnownIdentifiers known)
    {
        var map = new PlaceholderMap();

        // Longest first, so "Ravi Planted" wins over its part "Ravi".
        foreach (var name in NameVariants(known.Names).OrderByDescending(n => n.Length))
        {
            text = Regex.Replace(text, $@"(?<![\p{{L}}\d]){Regex.Escape(name)}(?![\p{{L}}\d])", _ => map.For("NAME", name), RegexOptions.IgnoreCase);
        }

        foreach (var uhid in known.Uhids.Where(u => !string.IsNullOrWhiteSpace(u)))
        {
            text = Regex.Replace(text, Regex.Escape(uhid.Trim()), _ => map.For("UHID", uhid.Trim()), RegexOptions.IgnoreCase);
        }

        // A known phone in any spacing ("98470 00111", "0471-2345678"); unknown mobiles are found by shape below.
        foreach (var digits in known.Phones.Select(Digits).Where(d => d.Length >= 6).Distinct())
        {
            var spaced = string.Join(@"[\s-]?", digits.Select(c => c.ToString()));
            text = Regex.Replace(text, $@"(?<!\d){spaced}(?!\d)", m => map.For("PHONE", m.Value, Last10(digits)));
        }

        text = Email().Replace(text, m => map.For("EMAIL", m.Value));
        text = Phone().Replace(text, m => map.For("PHONE", m.Value, Last10(Digits(m.Value))));
        text = AadhaarLike().Replace(text, m => map.For("ID", m.Value));
        text = UhidLike().Replace(text, m => map.For("UHID", m.Value));
        text = TitledName().Replace(text, m => m.Groups["lead"].Value + map.For("NAME", m.Groups["name"].Value));
        return new MaskedText(text, map.Placeholders);
    }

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

    // Indian mobile numbers: optional +91 / 91 / 0, then 10 digits starting 6-9, spaces or hyphens allowed after 5.
    [GeneratedRegex(@"(?<![\d\[])(?:\+?91[\s-]?|0)?[6-9]\d{4}[\s-]?\d{5}(?!\d)")]
    private static partial Regex Phone();

    [GeneratedRegex(@"(?<!\d)\d{4}[\s-]?\d{4}[\s-]?\d{4}(?!\d)")]
    private static partial Regex AadhaarLike();

    // A code with letters and at least four digits, six or more characters: "S07-2026-004512". "SpO2", "GCS15" do not match.
    [GeneratedRegex(@"(?<![\w\[-])(?=[A-Za-z0-9-]*\d(?:-?\d){3})(?=[A-Za-z0-9-]*[A-Za-z])[A-Za-z0-9][A-Za-z0-9-]{5,39}(?![\w-])")]
    private static partial Regex UhidLike();

    [GeneratedRegex(@"(?<lead>\b(?:Mr|Mrs|Ms|Miss|Smt|Sri|Shri|Kumari|Master|Baby|Dr)\.?\s+|\b(?:[Mm]y name is|[Nn]amed|[Cc]alled)\s+)(?<name>\p{Lu}[\p{L}'-]+(?:\s+\p{Lu}[\p{L}'-]+){0,2})")]
    private static partial Regex TitledName();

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
