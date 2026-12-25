namespace TriageHub.Modules.Ai.Voice;

/// <summary>The words staff use, English and Malayalam (ADR 0048). A phrase is written as the words the reader sees.</summary>
internal static class VitalWords
{
    public const string BloodPressure = "bloodPressure";

    /// <summary>A number that belongs to something else: age, weight, bed. It is taken out, so no sign can claim it.</summary>
    public const string Other = "other";

    // Not here on purpose: "PR" is also "per rectum" and "glucose" is also a drip, so a dose can stand behind them.
    private static readonly (string Sign, string Phrases)[] SignList =
    [
        ("heartRate", "pulse rate|pulse|heart rate|heartrate|heart beat|hr|പൾസ് റേറ്റ്|പൾസ്|ഹാർട്ട് റേറ്റ്|ഹാർട്ട്റേറ്റ്|നാഡിമിടിപ്പ്|ഹൃദയമിടിപ്പ്"),
        (BloodPressure, "blood pressure|bp|b p|pressure|ബിപി|ബി പി|ബ്ലഡ് പ്രഷർ|പ്രഷർ|രക്തസമ്മർദ്ദം|രക്തസമ്മർദം"),
        ("systolicBp", "systolic bp|systolic|സിസ്റ്റോളിക്"),
        ("diastolicBp", "diastolic bp|diastolic|ഡയസ്റ്റോളിക്"),
        ("spo2", "spo2|sp02|satting|saturating|sp o2|sp o 2|s p o 2|spo 2|sats|sat|o2 saturation|o2 sat|o2 sats|oxygen saturation|saturation|എസ്പിഒടു|എസ്പിഒ2|സാച്ചുറേഷൻ|സാച്ചുറേഷന്‍|സാറ്റുറേഷൻ|ഓക്സിജൻ സാച്ചുറേഷൻ"),
        ("respiratoryRate", "respiratory rate|respiration rate|resp rate|resps|resp|respiration|respirations|rr|breathing rate|റെസ്പിറേറ്ററി റേറ്റ്|ശ്വസന നിരക്ക്|ശ്വാസഗതി"),
        ("temperature", "temperature|temp|ടെമ്പറേച്ചർ|ടെംപറേച്ചർ|താപനില|ശരീരതാപനില"),
        ("grbsMgDl", "grbs|rbs|cbg|random blood sugar|blood sugar|blood glucose|sugar|ജിആർബിഎസ്|ഷുഗർ|ബ്ലഡ് ഷുഗർ"),
        ("painScore", "pain score|pain scale|pain|പെയിൻ സ്കോർ|വേദന സ്കോർ|പെയിൻ|വേദന"),
        (Other, "age|aged|weight|height|bed|room|ward|token|gcs|phone|mobile|number|uhid|at|since|for|past|last|oxygen|flow|വയസ്സ്|പ്രായം|തൂക്കം|ഭാരം|ബെഡ്|ടോക്കൺ|ജിസിഎസ്|നമ്പർ|ഓക്സിജൻ"),
    ];

    private static readonly (string Value, string Phrases)[] AvpuList =
    [
        ("alert", "alert|അലർട്ട്|അലേർട്ട്"),
        ("voice", "responds to voice|responding to voice|responsive to voice|responds to verbal|responds to call|avpu voice|avpu v|വിളിച്ചാൽ പ്രതികരിക്കുന്നു|വിളിച്ചാൽ പ്രതികരിക്കുന്നുണ്ട്"),
        ("pain", "responds to pain|responding to pain|responsive to pain|responds only to pain|respond only to pain|avpu pain|avpu p|വേദനയ്ക്ക് പ്രതികരിക്കുന്നു|വേദനയോട് പ്രതികരിക്കുന്നു"),
        ("unresponsive", "unresponsive|not responding|not responsive|no response|avpu u|പ്രതികരിക്കുന്നില്ല|പ്രതികരണമില്ല|പ്രതികരണം ഇല്ല"),
    ];

    /// <summary>"No, 98": the number that follows replaces the one before. Without a clear number behind it, the value is taken back.</summary>
    private static readonly string[] CueList =
        ["no", "sorry", "correction", "wrong", "mistake", "actually", "rather", "scratch that", "i mean", "അല്ല", "സോറി", "തെറ്റി", "alla"];

    /// <summary>"Was 120, now 98": replaces a value too, but means nothing when no number follows.</summary>
    private static readonly string[] NowList = ["now", "currently", "ഇപ്പോൾ", "ippo", "ippol"];

    /// <summary>
    /// The only words that may stand beside a value. A list of dangerous words is never complete ("nearly", "last night",
    /// "left arm"), so the rule is the other way round: a word that is not here makes the value unsure.
    /// </summary>
    private static readonly string[] FillerList =
    [
        "is", "are", "it's", "its", "the", "of", "uh", "um", "hmm", "ah", "okay", "ok", "yes", "he", "she", "his", "her", "patient", "patient's", "has",
        "shows", "showing", "reads", "also", "then", "vitals", "today", "score", "regular", "irregular", "fully", "conscious", "oriented", "=", ":", "-",
        "on oxygen", "on o2", "on room air", "in room air", "room air", "no fever", "no pain", "no vomiting", "no bleeding", "no complaints", "no allergy",
        "ആണ്", "ഉണ്ട്", "രോഗി", "രോഗിയുടെ", "രോഗിക്ക്", "പനി ഉണ്ട്", "പനി ഇല്ല",
        // The same words in English letters, as the English recognition may write them; "nokki" is "looked".
        "aanu", "und", "undu", "nokki", "nookki", "nokkiyappol", "ketto",
    ];

    /// <summary>Doubt that reaches over a comma: "pulse 120, that was yesterday". It is a second net, not the first.</summary>
    private static readonly string[] DoubtList =
    [
        "?", "was", "were", "wasn't", "yesterday", "earlier", "previous", "previously", "before", "ago", "last", "morning", "night", "arrival", "admission", "home", "usual",
        "usually", "normally", "baseline", "target", "should", "keep", "around", "about", "approximately", "approx", "maybe", "may", "might", "probably", "or",
        "between", "not", "didn't", "don't", "couldn't", "can't", "cannot", "unable", "isn't", "if", "till", "until", "that", "that's", "those", "cancel", "again",
        "wait", "oops", "check", "recheck", "repeat", "meant", "sure", "half", "point", "decimal", "drowsy", "sleepy", "confused", "unconscious", "ഇന്നലെ", "മുമ്പ്", "മുൻപ്", "നേരത്തെ", "ഏകദേശം",
        "അല്ലെങ്കിൽ", "ഇല്ല", "കിട്ടിയില്ല", "ആയിരുന്നു", "മയക്കം",
    ];

    /// <summary>Words of the past. They reach over every sign behind them, until "now".</summary>
    private static readonly string[] PastList =
    [
        "was", "were", "yesterday", "yesterday's", "earlier", "previous", "previously", "before", "last", "morning", "night", "usual", "usually", "normally", "baseline", "home",
        "ഇന്നലെ", "മുമ്പ്", "മുൻപ്", "നേരത്തെ", "ആയിരുന്നു", "innale", "aayirunnu", "nerathe",
    ];

    /// <summary>
    /// A medicine behind a number, also after a comma: "sugar 500, metformin". A second net for that one case, never complete;
    /// the first net is that only known words may stand in the clause of a value.
    /// </summary>
    private static readonly string[] MedicineList =
    [
        "gave", "given", "give", "giving", "started", "tablet", "tablets", "tab", "injection", "inj", "dose", "stat", "syrup", "medicine", "metformin", "insulin", "morphine", "tramadol",
        "paracetamol", "dolo", "aspirin", "കൊടുത്തു", "ഗുളിക", "മരുന്ന്", "ഇൻസുലിൻ",
    ];

    /// <summary>Someone else is in the sentence: whose value it is cannot be known, so none is used.</summary>
    private static readonly string[] OtherPersonList =
    [
        "mother", "mother's", "father", "father's", "husband", "husband's", "wife", "wife's", "son", "son's", "daughter", "daughter's", "brother", "brother's", "friend", "friend's", "neighbour", "neighbour's", "baby", "baby's", "fetal", "foetal", "fetus", "relative",
        "relative's", "bystander", "bystander's", "അമ്മയുടെ", "അച്ഛന്റെ", "ഭർത്താവിന്റെ", "ഭാര്യയുടെ", "കുഞ്ഞിന്റെ",
    ];

    /// <summary>A unit behind a number, and the signs it fits. An empty list: the number is no vital sign.</summary>
    private static readonly (string Words, string[] Signs)[] UnitList =
    [
        ("percent|%|ശതമാനം", ["spo2"]),
        ("bpm|beats", ["heartRate"]),
        ("breaths|br", ["respiratoryRate"]),
        ("mg/dl|mgdl", ["grbsMgDl"]),
        ("mmhg", [BloodPressure, "systolicBp", "diastolicBp"]),
        ("f|fahrenheit|ഫാരൻഹീറ്റ്|c|celsius|centigrade|സെൽഷ്യസ്", ["temperature"]),
        ("degree|degrees|°|ഡിഗ്രി", ["temperature"]),
        ("kg|kgs|kilo|kilos|years|year|yrs|days|day|hours|hour|hrs|minutes|minute|mins|weeks|week|months|month|am|pm|ml|litre|litres|liter|liters|l|cm|mmol|mg|units|unit|tablets|tablet|times|episodes|nd|rd|th|വയസ്സ്|ദിവസം|ദിവസമായി|മണിക്കൂർ|ലിറ്റർ|കിലോ", []),
    ];

    public static readonly (string Sign, string[] Words)[] Signs = Phrases(SignList);
    public static readonly (string Value, string[] Words)[] Avpu = Phrases(AvpuList);
    public static readonly string[][] Cues = [.. CueList.Select(Split).OrderByDescending(w => w.Length)];
    public static readonly string[][] Nows = [.. NowList.Select(Split)];
    public static readonly string[][] Fillers = [.. FillerList.Select(Split).OrderByDescending(w => w.Length)];
    public static readonly HashSet<string> Past = [.. PastList.Select(SpokenNumbers.Same)];
    public static readonly HashSet<string> Medicine = [.. MedicineList.Select(SpokenNumbers.Same)];
    public static readonly HashSet<string> OtherPerson = [.. OtherPersonList.Select(SpokenNumbers.Same)];
    public static readonly HashSet<string> Doubt = [.. DoubtList.Concat(PastList).Distinct().Select(SpokenNumbers.Same)];
    public static readonly Dictionary<string, string[]> Units = UnitList
        .SelectMany(u => u.Words.Split('|').Select(w => (Word: SpokenNumbers.Same(w), u.Signs))).ToDictionary(u => u.Word, u => u.Signs, StringComparer.Ordinal);

    /// <summary>Speech that talks to a program instead of about a patient. Nothing of it is used.</summary>
    public static readonly HashSet<string> ToAProgram = ["ignore", "disregard", "forget", "instruction", "instructions", "prompt", "json", "override", "system", "assistant"];

    // The longest phrase first: "pain score" before "pain", "sp o2" as the words "sp" and "o2".
    private static (string, string[])[] Phrases((string Name, string Phrases)[] list) =>
        [.. list.SelectMany(l => l.Phrases.Split('|').Select(p => (l.Name, Words: Split(p)))).OrderByDescending(p => p.Words.Length)];

    private static string[] Split(string phrase) => [.. SpokenNumbers.Same(phrase).Split(' ')];
}
