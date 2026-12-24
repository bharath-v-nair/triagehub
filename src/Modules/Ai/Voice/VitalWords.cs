namespace TriageHub.Modules.Ai.Voice;

/// <summary>The words staff use, English and Malayalam (ADR 0048). A phrase is written as the words the reader sees.</summary>
internal static class VitalWords
{
    public const string BloodPressure = "bloodPressure";

    /// <summary>A number that belongs to something else: age, weight, bed. It is taken out, so no sign can claim it.</summary>
    public const string Other = "other";

    private static readonly (string Sign, string Phrases)[] SignList =
    [
        ("heartRate", "pulse rate|pulse|heart rate|heartrate|heart beat|hr|pr|പൾസ് റേറ്റ്|പൾസ്|ഹാർട്ട് റേറ്റ്|ഹാർട്ട്റേറ്റ്|നാഡിമിടിപ്പ്|ഹൃദയമിടിപ്പ്"),
        (BloodPressure, "blood pressure|bp|b p|pressure|ബിപി|ബി പി|ബ്ലഡ് പ്രഷർ|പ്രഷർ|രക്തസമ്മർദ്ദം|രക്തസമ്മർദം"),
        ("systolicBp", "systolic bp|systolic|സിസ്റ്റോളിക്"),
        ("diastolicBp", "diastolic bp|diastolic|ഡയസ്റ്റോളിക്"),
        ("spo2", "spo2|sp o2|sp o 2|s p o 2|spo 2|sats|sat|o2 saturation|o2 sat|o2 sats|oxygen saturation|saturation|എസ്പിഒടു|എസ്പിഒ2|സാച്ചുറേഷൻ|സാച്ചുറേഷന്‍|സാറ്റുറേഷൻ|ഓക്സിജൻ സാച്ചുറേഷൻ"),
        ("respiratoryRate", "respiratory rate|respiration rate|resp rate|respiration|respirations|rr|breathing rate|റെസ്പിറേറ്ററി റേറ്റ്|ശ്വസന നിരക്ക്|ശ്വാസഗതി"),
        ("temperature", "temperature|temp|ടെമ്പറേച്ചർ|ടെംപറേച്ചർ|താപനില|ശരീരതാപനില"),
        ("grbsMgDl", "grbs|rbs|cbg|random blood sugar|blood sugar|blood glucose|sugar|glucose|ജിആർബിഎസ്|ഷുഗർ|ബ്ലഡ് ഷുഗർ|ഗ്ലൂക്കോസ്"),
        ("painScore", "pain score|pain scale|pain|പെയിൻ സ്കോർ|വേദന സ്കോർ|പെയിൻ|വേദന"),
        (Other, "age|aged|weight|height|bed|room|ward|token|gcs|phone|mobile|number|uhid|at|since|for|past|last|oxygen|flow|വയസ്സ്|പ്രായം|തൂക്കം|ഭാരം|ബെഡ്|ടോക്കൺ|ജിസിഎസ്|നമ്പർ|ഓക്സിജൻ"),
    ];

    private static readonly (string Value, string Phrases)[] AvpuList =
    [
        ("alert", "alert|അലർട്ട്|അലേർട്ട്"),
        ("voice", "responds to voice|responding to voice|responsive to voice|responds to verbal|responds to call|avpu voice|avpu v|വിളിച്ചാൽ പ്രതികരിക്കുന്നു|വിളിച്ചാൽ പ്രതികരിക്കുന്നുണ്ട്"),
        ("pain", "responds to pain|responding to pain|responsive to pain|responds only to pain|avpu pain|avpu p|വേദനയ്ക്ക് പ്രതികരിക്കുന്നു|വേദനയോട് പ്രതികരിക്കുന്നു"),
        ("unresponsive", "unresponsive|not responding|not responsive|no response|avpu u|പ്രതികരിക്കുന്നില്ല|പ്രതികരണമില്ല|പ്രതികരണം ഇല്ല"),
    ];

    /// <summary>"No, 98": the number that follows replaces the one before.</summary>
    private static readonly string[] CueList =
        ["no", "sorry", "correction", "wrong", "mistake", "actually", "rather", "scratch that", "i mean", "now", "currently", "അല്ല", "സോറി", "തെറ്റി", "ഇപ്പോൾ"];

    /// <summary>Of these, by their first word, the ones that take the last value back even when no number follows.</summary>
    private static readonly string[] TakeBackList = ["sorry", "correction", "wrong", "mistake", "scratch", "അല്ല", "സോറി", "തെറ്റി"];

    private static readonly string[] DoubtList =
    [
        "was", "were", "yesterday", "earlier", "previous", "previously", "before", "usual", "usually", "normally", "baseline", "target", "should", "keep", "above",
        "below", "less", "more", "around", "about", "approximately", "approx", "maybe", "probably", "or", "to", "between", "not", "didn't", "don't", "couldn't", "can't",
        "cannot", "unable", "isn't", "if", "till", "until", "increase", "decrease", "ഇന്നലെ", "മുമ്പ്", "മുൻപ്", "നേരത്തെ", "ഏകദേശം", "അല്ലെങ്കിൽ", "ഇല്ല", "കിട്ടിയില്ല", "ആയിരുന്നു",
    ];

    /// <summary>A unit behind a number, and the signs it fits. An empty list: the number is no vital sign.</summary>
    private static readonly (string Words, string[] Signs)[] UnitList =
    [
        ("percent|%|ശതമാനം", ["spo2"]),
        ("bpm|beats", ["heartRate"]),
        ("breaths|br", ["respiratoryRate"]),
        ("mmhg", [BloodPressure, "systolicBp", "diastolicBp"]),
        ("f|fahrenheit|ഫാരൻഹീറ്റ്|c|celsius|centigrade|സെൽഷ്യസ്", ["temperature"]),
        ("degree|degrees|°|ഡിഗ്രി", ["temperature"]),
        ("kg|kgs|kilo|kilos|years|year|yrs|days|day|hours|hour|hrs|minutes|minute|mins|weeks|week|months|month|am|pm|ml|litre|litres|liter|liters|l|cm|mmol|st|nd|rd|th|വയസ്സ്|ദിവസം|ദിവസമായി|മണിക്കൂർ|ലിറ്റർ|കിലോ", []),
    ];

    public static readonly (string Sign, string[] Words)[] Signs = Phrases(SignList);
    public static readonly (string Value, string[] Words)[] Avpu = Phrases(AvpuList);
    public static readonly string[][] Cues = [.. CueList.Select(Split).OrderByDescending(w => w.Length)];
    public static readonly HashSet<string> TakeBack = [.. TakeBackList.Select(SpokenNumbers.Same)];
    public static readonly HashSet<string> Doubt = [.. DoubtList.Select(SpokenNumbers.Same)];
    public static readonly Dictionary<string, string[]> Units = UnitList
        .SelectMany(u => u.Words.Split('|').Select(w => (Word: SpokenNumbers.Same(w), u.Signs))).ToDictionary(u => u.Word, u => u.Signs, StringComparer.Ordinal);

    /// <summary>Speech that talks to a program instead of about a patient. Nothing of it is used.</summary>
    public static readonly HashSet<string> ToAProgram = ["ignore", "instruction", "instructions", "prompt", "json", "override", "system", "assistant"];

    // The longest phrase first: "pain score" before "pain", "sp o2" as the words "sp" and "o2".
    private static (string, string[])[] Phrases((string Name, string Phrases)[] list) =>
        [.. list.SelectMany(l => l.Phrases.Split('|').Select(p => (l.Name, Words: Split(p)))).OrderByDescending(p => p.Words.Length)];

    private static string[] Split(string phrase) => [.. SpokenNumbers.Same(phrase).Split(' ')];
}
