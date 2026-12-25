using System.Globalization;

namespace TriageHub.Modules.Ai.Voice;

/// <summary>What the model says it heard: a sign, its value and the words.</summary>
internal sealed record HeardVital(string Sign, string Value, string Heard);

/// <param name="Value">A number as text with a point, or the AVPU word. Null when it was refused.</param>
/// <param name="Unit">For the temperature: <c>F</c> or <c>C</c>.</param>
/// <param name="Heard">The words of the transcript, cut out by code.</param>
/// <param name="Note"><c>unit_not_said</c> or <c>sounds_alike</c>.</param>
/// <param name="SoundsLike">The number that speech recognition could have confused with this one: 115 for 150.</param>
internal sealed record CheckedVital(string Sign, string? Value, string? Unit, string? Heard, string? Note, string? Problem, string? SoundsLike = null);

/// <summary>
/// The safety check of voice entry, in plain code (ADR 0048). The model only proposes. A value passes when its words stand
/// in the transcript, its digits are the digits of those words, it lies in the range a person can have, and the reader in
/// code does not read something else. A refused value stays empty with a reason; the nurse types it.
/// </summary>
internal static class VitalsCheck
{
    // Wide enough for the sickest patient, narrow enough to catch a slip of ten. Beyond it the nurse types the number.
    private static readonly Dictionary<string, (decimal Min, decimal Max)> Ranges = new(StringComparer.Ordinal)
    {
        ["heartRate"] = (20, 300),
        ["systolicBp"] = (40, 300),
        ["diastolicBp"] = (20, 200),
        ["respiratoryRate"] = (3, 80),
        ["spo2"] = (30, 100),
        ["grbsMgDl"] = (20, 999),
        ["painScore"] = (0, 10),
    };

    public static IReadOnlyList<string> Signs { get; } =
        ["heartRate", "systolicBp", "diastolicBp", "respiratoryRate", "spo2", "temperature", "grbsMgDl", "painScore", "avpu"];

    public static IReadOnlyList<CheckedVital> Check(string transcript, IReadOnlyList<HeardVital> heard)
    {
        var read = VitalsReader.Read(transcript);
        var seen = heard.Where(h => Signs.Contains(h.Sign)).DistinctBy(h => h.Sign).Select(h => One(transcript, read, h)).ToList();

        // One spoken number belongs to one sign. Two signs with the same place in the text: neither is sure.
        foreach (var same in seen.Where(s => s.Vital.Problem is null && s.At >= 0).GroupBy(s => s.At).Where(g => g.Count() > 1).ToList())
        {
            seen = [.. seen.Select(s => s.At == same.Key ? (s.Vital with { Value = null, Unit = null, Heard = null, Note = null, SoundsLike = null, Problem = VitalProblems.OtherSign }, -1) : s)];
        }

        // Half a blood pressure, or an upper value that is not above the lower one, is no blood pressure.
        var (upper, lower) = (seen.Find(s => s.Vital.Sign == "systolicBp").Vital, seen.Find(s => s.Vital.Sign == "diastolicBp").Vital);
        if ((upper ?? lower) is not null && !(Number(upper) > Number(lower)))
        {
            seen = [.. seen.Select(s => s.Vital is { Sign: "systolicBp" or "diastolicBp", Problem: null } ? (s.Vital with { Value = null, Heard = null, Note = null, SoundsLike = null, Problem = VitalProblems.Unreadable }, -1) : s)];
        }

        // A sign that the words name and the model left out: the nurse sees why it is empty.
        var left = read.Signs.Values.SelectMany(r => (r.Sign == VitalWords.BloodPressure ? ["systolicBp", "diastolicBp"] : new[] { r.Sign })
            .Select(s => new CheckedVital(s, null, null, null, null, read.Problem ?? r.Problem ?? VitalProblems.NotProposed)));
        return [.. seen.Select(s => s.Vital).Concat(left).DistinctBy(v => v.Sign)];
    }

    /// <summary>Without a model: what the reader in code found, through the same checks.</summary>
    public static IReadOnlyList<CheckedVital> CheckAlone(string transcript) => Check(transcript, [.. VitalsReader.Read(transcript).Signs.Values
        .Where(r => r.Problem is null)
        .SelectMany(r => (r.Sign == VitalWords.BloodPressure ? ["systolicBp", "diastolicBp"] : new[] { r.Sign })
            .Select((sign, n) => new HeardVital(sign, r.Avpu ?? r.Values[n].ToString(CultureInfo.InvariantCulture), transcript[r.Start..r.End])))]);

    /// <summary>"Fifteen" and "fifty", also behind a hundred: 115 and 150.</summary>
    private static int? Twin(int value) => (value % 100) switch
    {
        >= 13 and <= 19 and var teen => value - teen + (teen % 10 * 10),
        >= 30 and var tens when tens % 10 == 0 => value - tens + 10 + (tens / 10),
        _ => null,
    };

    private static decimal? Number(CheckedVital? vital) => vital?.Value is { } value ? decimal.Parse(value, CultureInfo.InvariantCulture) : null;

    private static (CheckedVital Vital, int At) One(string transcript, VitalsRead read, HeardVital heard)
    {
        (CheckedVital, int) Refuse(string problem) => (new CheckedVital(heard.Sign, null, null, null, null, problem), -1);
        if (read.Problem is { } all)
        {
            return Refuse(all);
        }

        var words = heard.Heard.Trim();
        if (words.Length == 0 || !transcript.Contains(words, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(VitalProblems.NotInTranscript);
        }

        // The words can stand in the text more than once ("98 ... 98"); any of these places may be the one.
        bool Within(int start, int end)
        {
            for (var at = transcript.IndexOf(words, StringComparison.OrdinalIgnoreCase); at >= 0; at = transcript.IndexOf(words, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                if (at <= start && end <= at + words.Length)
                {
                    return true;
                }
            }

            return false;
        }

        // "BP 120/80, no, diastolic 90": the whole and a part of it were both said. Which one is right?
        if (heard.Sign is "systolicBp" or "diastolicBp" && read.Signs.ContainsKey(VitalWords.BloodPressure) && (read.Signs.ContainsKey("systolicBp") || read.Signs.ContainsKey("diastolicBp")))
        {
            return Refuse(VitalProblems.SaidTwice);
        }

        var part = heard.Sign is "systolicBp" or "diastolicBp" && read.Signs.ContainsKey(VitalWords.BloodPressure) ? VitalWords.BloodPressure : heard.Sign;
        read.Signs.TryGetValue(part, out var reading);
        if (reading?.Problem is { } problem)
        {
            return Refuse(problem);
        }

        if (heard.Sign == "avpu")
        {
            // A state of mind is only accepted from words that the code knows.
            return reading is null ? Refuse(VitalProblems.NotInTranscript)
                : reading.Avpu != heard.Value ? Refuse(VitalProblems.OtherNumber)
                : (new CheckedVital("avpu", reading.Avpu, null, transcript[reading.Shown], null, null), reading.Start);
        }

        if (!decimal.TryParse(heard.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return Refuse(VitalProblems.OtherNumber);
        }

        if (reading is null)
        {
            // The words hold no sign that the code knows for this number: "gave Dolo 650", "burns 40 percent". Never a vital sign.
            return Refuse(!SpokenNumbers.Read(words).Any(w => w.Value == value) ? VitalProblems.OtherNumber
                : read.Signs.Values.Any(r => r.Values.Contains(value)) ? VitalProblems.OtherSign : VitalProblems.SignNotNamed);
        }

        var spoken = reading.Numbers[heard.Sign == "diastolicBp" && part == VitalWords.BloodPressure ? 1 : 0];
        if (spoken.Value != value || !Within(reading.Start, reading.End))
        {
            return Refuse(VitalProblems.OtherNumber);
        }

        var unit = reading.Unit;
        string? note = null;
        string? twin = null;
        if (heard.Sign == "temperature")
        {
            // 30 to 43 can only be °C, 86 to 110 only °F. A unit that was said must agree; nothing is converted.
            var byRange = value is >= 30 and <= 43 ? "C" : value is >= 86 and <= 110 ? "F" : null;
            var said = unit is null ? null : unit[0] is 'f' or 'ഫ' ? "F" : unit[0] is 'c' or 'സ' ? "C" : null;
            if (byRange is null || (said is not null && said != byRange))
            {
                return Refuse(byRange is null ? VitalProblems.OutOfRange : VitalProblems.WrongUnit);
            }

            (unit, note) = (byRange, said is null ? "unit_not_said" : null);
        }
        else if (Ranges[heard.Sign] is var range && (value < range.Min || value > range.Max || value != decimal.Truncate(value)))
        {
            return Refuse(VitalProblems.OutOfRange);
        }
        else
        {
            unit = null;
            // The Malayalam number words do not sound alike.
            if (Twin((int)value) is { } other && other >= range.Min && other <= range.Max && !transcript[spoken.Start..spoken.End].Any(c => c is >= '\u0D00' and <= '\u0D7F'))
            {
                (note, twin) = ("sounds_alike", other.ToString(CultureInfo.InvariantCulture));
            }
        }

        return (new CheckedVital(heard.Sign, value.ToString("0.##", CultureInfo.InvariantCulture), unit, transcript[reading.Shown], note, null, twin),
            reading.Start + (heard.Sign == "diastolicBp" ? 1 : 0));
    }
}
