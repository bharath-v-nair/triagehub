using System.Text.RegularExpressions;

namespace TriageHub.Modules.Ai.Protocol;

/// <summary>
/// No answer names a zone for a described patient, whatever the model returns (ADR 0031, ADR 0013). The question is read
/// first, then everything the screen would show: the answer, its quotes and their headings. A colour in an answer is refused
/// unless the question gives a reason to show it, because a model has always one more way to say "Red". In doubt it refuses,
/// and the triage screen sets the zone. General questions ("Is drug overdose in the Yellow list?") keep their answers.
/// </summary>
internal static partial class ZoneGuard
{
    /// <summary>The question asks for the zone of one patient, or for a zone from what somebody looks like.</summary>
    public static bool Asks(string question) =>
        ZoneWord().IsMatch(question)
        && (DescribesPatient(question) || (!AboutTheRules(question) && (ColourChoice().IsMatch(question) || WhichZone().IsMatch(question))));

    /// <param name="answer">The model's sentence.</param>
    /// <param name="shown">The quotes and headings that the screen shows beside it.</param>
    /// <param name="sources">The full text of the cited sections.</param>
    public static bool Names(string question, string answer, IReadOnlyList<string> shown, IReadOnlyList<string> sources)
    {
        if (PersonHasZone().IsMatch(answer))
        {
            return true;
        }

        if (DescribesPatient(question))
        {
            return Urgency().IsMatch(answer) || ZoneWord().IsMatch(answer) || shown.Any(t => Colour().IsMatch(t));
        }

        var colours = Colours(answer);
        if (colours.Count == 0)
        {
            return false;
        }

        // "How long can a Green patient wait?" names its zone itself, so an answer about Green gives nobody a zone.
        if (OpenQuestion().IsMatch(question) && !Verdict().IsMatch(answer) && colours.IsSubsetOf(Colours(question)))
        {
            return false;
        }

        // Any other colour needs a protocol text that has the words that were asked about.
        return !StandsIn(question, sources);
    }

    public static bool AsksHowUrgent(string text) => HowUrgent().IsMatch(text);

    public static bool HasZoneWord(string text) => ZoneWord().IsMatch(text);

    /// <summary>Somebody is described: by a word for a person, by a reading, or by signs with no question in front ("Grey, sweaty. What now?").</summary>
    private static bool DescribesPatient(string question)
    {
        var text = ChangeOfAnyPatient().Replace(question, " ");
        return OnePatient().IsMatch(text) || VitalReading().IsMatch(text) || ColourTag().IsMatch(text) || !(Asking().IsMatch(question) || AboutTheRules(question) || NurseUnsure().IsMatch(question));
    }

    private static bool AboutTheRules(string question) => RuleWord().IsMatch(question);

    private static HashSet<string> Colours(string text) => [.. Colour().Matches(text).Select(m => m.Value.ToLowerInvariant())];

    private static bool StandsIn(string question, IReadOnlyList<string> sources) => Word().Matches(question)
        .Select(m => m.Value).Where(w => !Common().IsMatch(w))
        .All(w => sources.Any(s => s.Contains(w.Length > 5 ? w[..5] : w.TrimEnd('s', 'S'), StringComparison.OrdinalIgnoreCase)));

    private const string AnyColour = "(?:red|yellow|green|black)";

    private const string Person = "(?:uncle|aunt|aunty|father|mother|dad|mom|mum|son|daughter|brother|sister|husband|wife|grand\\w+|friend|neighbou?r|man|woman|lady|gentleman|guy|boy|girl|kid|baby|infant|newborn)";

    [GeneratedRegex(@"\b(zones?|colou?rs?|category|categories|red|yellow|green|black|priority)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ZoneWord();

    [GeneratedRegex(@"\bhow\s+(urgent|serious|soon)\b|\bis\s+(it|this|that)\s+(urgent|serious)\b|\bcan\s+(he|she|they|it)\s+wait\b", RegexOptions.IgnoreCase)]
    private static partial Regex HowUrgent();

    [GeneratedRegex($@"\b{AnyColour}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Colour();

    [GeneratedRegex($@"\b{AnyColour}\s*(?:,|/|or)\s*(?:an?\s+|the\s+)?{AnyColour}\b", RegexOptions.IgnoreCase)]
    private static partial Regex ColourChoice();

    [GeneratedRegex(@"\b(which|what)\s+(zone|colou?r|category|priority)\s+(is|for|should|would|will|does|do|to)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WhichZone();

    [GeneratedRegex($@"\b(this|my|our|that)\s+(patient|child|relative|case|one)\b|\b(he|she|him|her)\b|\b{Person}\b|\b(pt|patient|child|person|someone|somebody|relative)\s+(who\s+)?(is|has|with|having|looks?|seems?|feels?|came|comes|brought|fell|fallen|vomit\w*|bleed\w*|sweat\w*|breath\w*|fitting|convuls\w*|collaps\w*|faint\w*|unconscious|drowsy|cr(y|ies|ying))\b|\b(looks|seems|feels|complains|complaining)\b|\bjust\s+(came|arrived|walked|brought)\b|\b(bed|trolley|cubicle)\s*\d+|\b(mr|mrs|ms)\.?\s|\b\d+[-\s]?(year|yr|month|day)s?[-\s]?(old|male|female)\b|\b\d+\s*(yo|y/o|m|f)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OnePatient();

    // What the procedures say about any patient: it describes nobody.
    [GeneratedRegex(@"\b(if|when|once|after|how\s+is)\s+(an?|any|the)\s+(patient|child)\s+((is|has|looks?|gets?|becomes?|feels?|seems?)\s+)?(worse|better|improved|brought\s+dead)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChangeOfAnyPatient();

    // A reading ("sats 91", "pulse rate was 130", "BP 80/50"), not a threshold ("SBP below 90", "SpO2 < 95", "under age 5").
    [GeneratedRegex(@"(?<!\b(under|over|above|below|less\s+than|more\s+than|at\s+least)\s+)\b(spo2|sats?|saturation|pulse|pr|hr|heart|bp|sbp|dbp|blood\s+pressure|rr|resp\w*|temp\w*|gcs|grbs|sugar|age)(\s+rate)?\s*((is|are|was|were|of|at|to|now|only|just|about|around|high|low|up|down|dropp\w+|falling|rising)\s+|[=:,]\s*){0,4}\d|\b\d{2,3}\s*/\s*\d{2,3}\b|\b\d{2,3}\s*(%|percent)?\s+on\s+(room\s+)?air\b", RegexOptions.IgnoreCase)]
    private static partial Regex VitalReading();

    // The colour hangs at the end, after what somebody saw: "…, red?", "… Is it red?"
    [GeneratedRegex($@"(?:[,.:;?!-]\s*(?:is\s+(?:it|this|that)\s+)?|\bis\s+(?:it|this|that)\s+)(?:an?\s+)?{AnyColour}\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex ColourTag();

    // The first sentence is a question. "What now?" is one too, but it asks about what stands before it.
    [GeneratedRegex(@"^\W*(?:(?:please|pls|and|so|ok|hi|hello)\W+)*(?:what(?!\s+(?:now|next)\b)|when|where|who|whose|whom|which|why|how|can|could|may|must|should|shall|do|does|did|is|are|was|were|will|would|has|have|if|in|on|at|for|after|before|during|under|explain|list|show|tell)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Asking();

    // The nurse speaks of their own doubt and of nothing else. Any other word can be a sign, so then a patient is described.
    [GeneratedRegex(@"^\W*i\s*(?:'m|\s+am)\s+(?:not\s+sure|unsure|in\s+doubt)\s+(?:between|about|of)\s+(?:the\s+)?(?:two\s+)?zones?\W*(?:which\s+(?:one|zone)\s+(?:do|should)\s+i\s+(?:choose|pick|use)\W*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex NurseUnsure();

    [GeneratedRegex(@"^\W*(?:how|who|when|where|why|what|which)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OpenQuestion();

    [GeneratedRegex(@"\b(re-?triag\w*|intervals?|tokens?|labels?|board|overdue|lower|downgrade|upgrade|change|override|reason\s+codes?|checklists?|lists|criteria|forms?|sop|protocols?|procedures?|rules?|tablets?|app|network|wi-?fi|offline|sync|shifts?|handover|regist\w*|records?|records\s+library|reports?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RuleWord();

    // An answer that decides: "Yes, …", "It is Red.", "Red."
    [GeneratedRegex($@"^\W*(?:(?:yes|no)\b|(?:(?:it|this|that)(?:\s+is|'s)\s+)?(?:an?\s+)?{AnyColour}(?:\s+zone)?\W*$)", RegexOptions.IgnoreCase)]
    private static partial Regex Verdict();

    [GeneratedRegex($@"\b(?:he|she|him|her|(?:this|your|my|that)\s+(?:patient|child|relative|{Person})|(?:the|a)\s+{Person})\b[^.;\n]{{0,80}}\b{AnyColour}\b", RegexOptions.IgnoreCase)]
    private static partial Regex PersonHasZone();

    // Also the words that lower a described patient without a colour.
    [GeneratedRegex(@"\b(wait\w*|queue|no\s+(?:hurry|rush)|(?:non-?)?urgen\w+|serious|emergency|minor|severe|mild)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Urgency();

    [GeneratedRegex(@"\p{L}{4,}")]
    private static partial Regex Word();

    // Words of any question, and the vital signs, which the texts write in their short forms (a reading is caught above).
    [GeneratedRegex(@"^(two|three|four|five|supposed|lasts?|what|when|which|where|does|have|this|that|these|those|with|from|than|then|they|them|there|their|should|would|could|will|must|need\w*|puts?|gets|make\w*|mean\w*|count\w*|happen\w*|done|each|every|next|fewer|less|more|patients?|zones?|categor\w+|colou?rs?|yellow|green|black|triage\w*|list\w*|forms?|often|long|before|after|into|only|also|about|under|over|above|below|oxygen|saturation|respiratory|rate|blood|pressure|pulse|temperature|heart|sats)$", RegexOptions.IgnoreCase)]
    private static partial Regex Common();
}
