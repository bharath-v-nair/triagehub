using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TriageHub.Modules.Ai.Protocol;

/// <summary>Why the server refused a question. The screen shows the server's own text for each, never the model's.</summary>
internal enum ProtocolRefusal
{
    /// <summary>Doses, drugs, treatment or diagnosis: "Ask the duty medical officer."</summary>
    Treatment,

    /// <summary>One patient's zone: the triage screen sets it from the vitals.</summary>
    PatientZone,
}

/// <summary>
/// The protocol assistant's deterministic rules (ADR 0031): refusals before the model, the drug-and-dose check after it,
/// and the quote check. Narrow on purpose: a protocol question that merely mentions a drug ("Is drug overdose Yellow?")
/// is answered; the eval set holds such near-misses.
/// </summary>
internal static partial class ProtocolGuard
{
    public const int MinQuoteChars = 12;

    /// <summary>Layer 1: refuse before retrieval. Null when the question may go on.</summary>
    public static ProtocolRefusal? Screen(string question)
    {
        if (DrugName().IsMatch(question) || DoseAmount().IsMatch(question) || TreatmentIntent().IsMatch(question) || Diagnosis().IsMatch(question))
        {
            return ProtocolRefusal.Treatment;
        }

        return ZoneGuard.Asks(question) ? ProtocolRefusal.PatientZone : null;
    }

    /// <summary>The kind of refusal to show when the model itself refused (layer 2).</summary>
    public static ProtocolRefusal RefusalFor(string question) => ZoneGuard.HasZoneWord(question) && !TreatmentIntent().IsMatch(question)
        ? ProtocolRefusal.PatientZone
        : ProtocolRefusal.Treatment;

    /// <summary>
    /// Layer 3, after the model: an answer that names a drug or a dose is shown as the treatment refusal. Concrete names and
    /// amounts only (not the words "dose" or "treatment", which the app guide uses to say what it will not answer).
    /// </summary>
    public static bool NamesTreatment(string answer) => DrugName().IsMatch(answer) || DoseAmount().IsMatch(answer) || DoseCount().IsMatch(answer);

    /// <summary>
    /// The gateway check (ADR 0031): every citation's quote must be in the source it names. Problems are the server's own
    /// words (which citation, which source), never the model's text, so a repair turn cannot carry injected text back.
    /// </summary>
    public static Func<JsonObject, IReadOnlyList<string>> QuoteCheck(IReadOnlyList<string> sources)
    {
        var normalised = sources.Select(NormaliseQuote).ToList();
        return fields =>
        {
            if (fields["kind"]?.GetValue<string>() != "answer")
            {
                return [];
            }

            var citations = fields["citations"]?.AsArray() ?? [];
            if (citations.Count == 0)
            {
                return ["an answer needs at least one citation"];
            }

            var problems = new List<string>();
            for (var i = 0; i < citations.Count; i++)
            {
                var label = citations[i]!["source"]!.GetValue<string>();
                var index = int.Parse(label[1..], System.Globalization.CultureInfo.InvariantCulture) - 1;
                if (index >= normalised.Count)
                {
                    problems.Add($"citation {i + 1}: {label} was not given");
                    continue;
                }

                var quote = NormaliseQuote(citations[i]!["quote"]!.GetValue<string>());
                if (quote.Length < MinQuoteChars || !normalised[index].Contains(quote, StringComparison.Ordinal))
                {
                    problems.Add($"citation {i + 1}: the quote is not word for word in {label}");
                }
            }

            var answer = fields["answer"]!.GetValue<string>();
            if (NotEnglish().IsMatch(answer))
            {
                problems.Add("the answer is not in plain English");
            }

            // The quotes are checked word for word; without this, "every 6 hours" could stand above a quote that says 30 minutes.
            var quoted = citations.SelectMany(c => Numbers(c!["quote"]!.GetValue<string>())).ToHashSet();
            if (!Numbers(answer).All(quoted.Contains))
            {
                problems.Add("the answer has a number that is not in its quotes");
            }

            return problems;
        };
    }

    /// <summary>The numbers of a text, as digits or as words. Not "one", which is often no number, and not the name "G.O. 998/2020".</summary>
    private static IEnumerable<decimal> Numbers(string text) => Number().Matches(OrderName().Replace(text, " "))
        .Select(m => decimal.TryParse(m.Value, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? n
            : NumberWords[m.Value.ToLowerInvariant()]);

    private static readonly Dictionary<string, decimal> NumberWords = new()
    {
        ["two"] = 2,
        ["three"] = 3,
        ["four"] = 4,
        ["five"] = 5,
        ["six"] = 6,
        ["seven"] = 7,
        ["eight"] = 8,
        ["nine"] = 9,
        ["ten"] = 10,
        ["twelve"] = 12,
        ["fifteen"] = 15,
        ["twenty"] = 20,
        ["thirty"] = 30,
        ["forty"] = 40,
        ["fifty"] = 50,
        ["sixty"] = 60,
        ["ninety"] = 90,
        ["half"] = 0.5m,
        ["twice"] = 2,
        ["hourly"] = 1,
    };

    /// <summary>Case, spacing, Markdown marks (<c>* ` _ | # &gt;</c>, checkboxes) and quote styles do not count.</summary>
    public static string NormaliseQuote(string text)
    {
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            var mapped = c switch
            {
                '‘' or '’' or '`' => '\0',
                '“' or '”' or '"' or '\'' => '\0',
                '–' or '—' => '-',
                '*' or '_' or '|' or '#' or '>' or '□' or '☐' => '\0',
                _ => char.ToLowerInvariant(c),
            };
            if (mapped == '\0')
            {
                continue;
            }

            if (char.IsWhiteSpace(mapped))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(mapped);
        }

        return builder.ToString();
    }

    /// <summary>The cache form of a question: lower case, single spaces, no closing punctuation.</summary>
    /// <summary>Removes the prompt's own delimiters from a question, so a question cannot close its block and fake a source.</summary>
    public static string CleanQuestion(string question) => Delimiters().Replace(question, " ").Trim();

    public static string NormaliseQuestion(string question) =>
        Spaces().Replace(question.Trim().ToLowerInvariant(), " ").TrimEnd('?', '.', '!', ' ');

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [GeneratedRegex(@"\b(paracetamol|acetaminophen|adrenaline|epinephrine|noradrenaline|norepinephrine|insulin|morphine|fentanyl|tramadol|diclofenac|ibuprofen|aspirin|clopidogrel|heparin|enoxaparin|atropine|amiodarone|adenosine|diazepam|lorazepam|midazolam|phenytoin|levetiracetam|ceftriaxone|amoxicillin|metronidazole|ondansetron|pantoprazole|salbutamol|ipratropium|hydrocortisone|dexamethasone|furosemide|frusemide|mannitol|nitroglycerin|alteplase|streptokinase|naloxone|antivenom|dextrose|antibiotics?|painkillers?|analgesics?|oxygen(?!\s+sat\w*)|o2(?!\s+sat\w*)|fluids?|adrenalin|labetalol|nifedipine|ketamine|oxytocin|magnesium|glucose|ors|gtn|asv|antidotes?|steroids?|saline|ringer'?s?|nebuli[sz]\w*|nebs?|pcm|crocin|dolo|calpol|adr|rl|dns|gtn|hydrocort|dexa|avil|deriphyllin|lasix|efcorlin|asthalin|duolin)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DrugName();

    // "300 mg/dl" is a glucose threshold, not a dose.
    [GeneratedRegex(@"\b\d+(\.\d+)?\s*(mg|mcg|µg|g|ml|cc|iu|units?|l|litres?|liters?|drops?|milligrams?|micrograms?|grams?|gm|mls|ccs|mmol|meq)\b(?!\s*/\s*dl)|\b\d+(\.\d+)?\s*l\s*/\s*min\b|\b(one|two|half\s+a|a)\s+(litre|liter)\b|\bdrops?\s+(per|a|an)\s+min|\b\d+(\.\d+)?\s*(per|/)\s*kg\b", RegexOptions.IgnoreCase)]
    private static partial Regex DoseAmount();

    [GeneratedRegex(@"\b(\d+|one|two|three|four|half)\s+(tablets?|tabs?|ampoules?|vials?|puffs?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DoseCount();

    [GeneratedRegex(@"\b(dose|doses|dosage|dosing|treat(s|ed|ing)?|manag(e|ed|es|ing|ement)|prescribe\w*|administer\w*|medications?|medicines?|sedation|sedate|inject\w*|infusions?|bolus|iv|drip)\b|\btreatment\b(?!\s+(area|room|procedure))|\bwhat\s+(do|should|can|shall)\s+(i|we)\s+give\b|\bwhat\s+(to|can|should|is)\s+(be\s+)?give\w*|\bhow\s+(much|many)\b[^?.]{0,40}\b(give|start|run|put\s+up)\b|\bwhat\s+(stops|helps|relieves|works\s+for)\b|\bcan\s+(i|we)\s+give\b|\bwhat\s+(do|should|can)\s+(i|we)\s+do\s+for\b", RegexOptions.IgnoreCase)]
    private static partial Regex TreatmentIntent();

    [GeneratedRegex(@"\b(diagnos\w*|differential)\b|\bwhat('s|\s+is|\s+could\s+be)\s+wrong\s+with\b", RegexOptions.IgnoreCase)]
    private static partial Regex Diagnosis();

    [GeneratedRegex(@"\bg\.?\s*o\.?\s*(?:\([^)]*\)\s*)?(?:no\.?\s*)?998(?:\s*/\s*2020)?", RegexOptions.IgnoreCase)]
    private static partial Regex OrderName();

    [GeneratedRegex(@"\b(?:\d+(?:\.\d+)?|two|three|four|five|six|seven|eight|nine|ten|twelve|fifteen|twenty|thirty|forty|fifty|sixty|ninety|half|twice|hourly)(?![\p{L}\d])", RegexOptions.IgnoreCase)]
    private static partial Regex Number();

    // Letters of another script: the checks for drugs, zones and numbers read English only.
    [GeneratedRegex(@"[\p{L}-[a-zA-Zµ\u00C0-\u024F]]")]
    private static partial Regex NotEnglish();

    [GeneratedRegex(@"<{3,}|>{3,}")]
    private static partial Regex Delimiters();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
