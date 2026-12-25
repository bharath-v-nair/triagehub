using System.Text.RegularExpressions;

namespace TriageHub.Modules.Ai.Protocol;

/// <summary>
/// No answer names a zone for a described patient, whatever the model returns (ADR 0031, ADR 0013). The question is read
/// first, then everything the screen would show: the answer, its quotes and their headings. In doubt it refuses, and the
/// triage screen sets the zone. General questions ("Is drug overdose in the Yellow list?") keep their answers.
/// </summary>
internal static partial class ZoneGuard
{
    /// <summary>The question asks for the zone of one patient, or for a zone from what somebody looks like.</summary>
    public static bool Asks(string question) =>
        ZoneWord().IsMatch(question) && (DescribesPatient(question) || ColourChoice().IsMatch(question) || WhichZone().IsMatch(question));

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
            return Urgency().IsMatch(answer) || shown.Append(answer).Any(t => Colour().IsMatch(t));
        }

        // "X is Red" answers a general question only when the protocol text itself has the words that were asked about.
        // "Grey, sweaty, cold hands?" is a patient, although no word says so.
        return Assigns().IsMatch(answer) && !StandsIn(question, sources);
    }

    public static bool HasZoneWord(string text) => ZoneWord().IsMatch(text);

    private static bool DescribesPatient(string question) => OnePatient().IsMatch(question) || VitalReading().IsMatch(question);

    private static bool StandsIn(string question, IReadOnlyList<string> sources) => Word().Matches(question)
        .Select(m => m.Value).Where(w => !Common().IsMatch(w))
        .All(w => sources.Any(s => s.Contains(w.Length > 5 ? w[..5] : w.TrimEnd('s', 'S'), StringComparison.OrdinalIgnoreCase)));

    private const string AnyColour = "(?:red|yellow|green|black)";

    private const string Person = "(?:uncle|aunt|aunty|father|mother|dad|mom|mum|son|daughter|brother|sister|husband|wife|grand\\w+|friend|neighbou?r|man|woman|lady|gentleman|guy|boy|girl|baby|infant)";

    [GeneratedRegex(@"\b(zone|colou?r|category|red|yellow|green|black|priority)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ZoneWord();

    [GeneratedRegex($@"\b{AnyColour}\b", RegexOptions.IgnoreCase)]
    private static partial Regex Colour();

    [GeneratedRegex($@"\b{AnyColour}\s*(?:,|/|or)\s*(?:an?\s+|the\s+)?{AnyColour}\b", RegexOptions.IgnoreCase)]
    private static partial Regex ColourChoice();

    [GeneratedRegex(@"\b(which|what)\s+(zone|colou?r|category|priority)\s+(is|for|should|would|will|does|do|to)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WhichZone();

    [GeneratedRegex($@"\b(this|my|our|that)\s+(patient|child|relative|case|one)\b|\b(he|she|him|her)\b|\b(a|an|the|this|that|my|our|his|one)\s+(?:[\w-]+\s+){{0,3}}?{Person}\b|\b(patient|child|person|someone|somebody|relative)\s+(who\s+)?(is|has|with|having|looks?|seems?|feels?)\b|\b(looks|seems|feels|complains|complaining)\b|\b(bed|trolley|cubicle)\s*\d+|\b(mr|mrs|ms)\.?\s|\b\d+[-\s]?(year|yr|month|day)s?[-\s]?(old|male|female)\b|\b\d+\s*(yo|y/o)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OnePatient();

    // A reading ("sats 91", "SpO2 of 88", "BP 80/50"), not a threshold ("SBP below 90", "SpO2 < 95", "under age 5").
    [GeneratedRegex(@"(?<!\b(under|over|above|below|less\s+than|more\s+than|at\s+least)\s+)\b(spo2|sats?|saturation|pulse|pr|hr|heart\s+rate|bp|sbp|dbp|blood\s+pressure|rr|resp\w*(\s+rate)?|temp\w*|gcs|grbs|sugar|age)\s*(is|of|=|:|at)?\s*\d|\b\d{2,3}\s*/\s*\d{2,3}\b", RegexOptions.IgnoreCase)]
    private static partial Regex VitalReading();

    [GeneratedRegex($@"\b(?:he|she|him|her|(?:this|your|my|that)\s+(?:patient|child|relative|{Person})|(?:the|a)\s+{Person})\b[^.;\n]{{0,80}}\b{AnyColour}\b", RegexOptions.IgnoreCase)]
    private static partial Regex PersonHasZone();

    // Also the words that lower a described patient without a colour.
    [GeneratedRegex(@"\b(can\s+wait|not\s+(?:\w+\s+)?(?:urgent|serious|an\s+emergency)|non-?urgent|minor|(?:most|very|highest|lowest|high|low|top|first|more|less)\s+(?:urgent|urgency|priority)|priority\s+\d|category\s+\d)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Urgency();

    [GeneratedRegex($@"^\W*(?:(?:yes|no)\W+)?(?:(?:it|this|that)(?:\s+is|'s)\s+)?(?:an?\s+|the\s+)?{AnyColour}\b(?!\s+(?:zone\s+)?patients)|\b(?:is|are|as|be|to|in|into|on|under|=|:)\s+(?:in\s+|on\s+)?(?:an?\s+|the\s+)?{AnyColour}\b(?!\s+(?:zone\s+)?patients)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Assigns();

    [GeneratedRegex(@"\p{L}{4,}")]
    private static partial Regex Word();

    // Words of any question, and the vital signs, which the texts write in their short forms (a reading is caught above).
    [GeneratedRegex(@"^(two|three|four|five|what|when|which|where|does|have|this|that|these|those|with|from|than|then|they|them|there|their|should|would|could|will|must|need\w*|puts?|make\w*|mean\w*|count\w*|happen\w*|fewer|less|more|patients?|zones?|categor\w+|colou?rs?|yellow|green|black|triage\w*|list\w*|forms?|often|long|before|after|into|only|also|about|under|over|above|below|oxygen|saturation|respiratory|rate|blood|pressure|pulse|temperature|heart|sats)$", RegexOptions.IgnoreCase)]
    private static partial Regex Common();
}
