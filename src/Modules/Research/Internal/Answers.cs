using System.Globalization;
using System.Text.RegularExpressions;

namespace TriageHub.Modules.Research.Internal;

/// <summary>
/// What a site may answer to a data query, by the field asked about: codes and checked values only, never free text, so no name
/// can reach the analyst (ADR 0033).
/// </summary>
internal static partial class Answers
{
    public static readonly string[] PhoneReasons = ["no_phone", "unconscious", "refused", "not_known"];

    /// <summary>The lowering reasons of ADR 0023 §4, without those that need a note.</summary>
    public static readonly string[] OverrideReasons = ["remeasured_normal", "normal_for_patient", "wrong_reading", "doctor_advised"];

    private static readonly Dictionary<string, (decimal Low, decimal High)> Vitals = new()
    {
        ["temperature_c"] = (25, 45),
        ["respiratory_rate"] = (0, 100),
        ["spo2"] = (0, 100),
        ["heart_rate"] = (0, 300),
        ["systolic_bp"] = (0, 300),
    };

    /// <summary>The stored form of a correct answer, or null when the answer or its value is not allowed for this check.</summary>
    public static (string Answer, string? NewValue)? Accept(string checkCode, string field, string? answer, string? value, DateTimeOffset now)
    {
        if (answer is "corrected")
        {
            // The question about a second registration is not about its time.
            return checkCode != "duplicate_registration" && Value(field, value?.Trim(), now) is { } clean ? (answer, clean) : null;
        }

        var allowed = answer switch
        {
            // The desk settled the paper form; the next refresh shows if that is so.
            "confirmed" when checkCode == Checks.EntriesDiffer => true,
            "confirmed" => !checkCode.EndsWith("_missing", StringComparison.Ordinal) && !checkCode.EndsWith("_impossible", StringComparison.Ordinal),
            "not_available" => checkCode is not ("duplicate_registration" or Checks.EntriesDiffer),
            "duplicate" => checkCode == "duplicate_registration",
            _ => false,
        };
        return allowed && string.IsNullOrWhiteSpace(value) ? (answer!, null) : null;
    }

    /// <summary>The limits of keying in a paper form: the arrival on its day, the examination on that day or the next, in Indian time.</summary>
    public static bool OnFormDay(string field, string time, DateOnly day)
    {
        var at = DateOnly.FromDateTime(DateTimeOffset.Parse(time, CultureInfo.InvariantCulture).ToOffset(new TimeSpan(5, 30, 0)).DateTime);
        return at >= day && at <= day.AddDays(field == "arrived_at" ? 0 : 1);
    }

    [GeneratedRegex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d(:\d\d(\.\d{1,7})?)?(Z|[+-]\d\d:\d\d)$", RegexOptions.CultureInvariant)]
    private static partial Regex Offset();

    private static string? Value(string field, string? value, DateTimeOffset now)
    {
        if (Vitals.TryGetValue(field, out var range))
        {
            return decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && number >= range.Low && number <= range.High
                && decimal.Round(number, 1) == number ? number.ToString("0.#", CultureInfo.InvariantCulture) : null;
        }

        return field switch
        {
            "phone_reason" => PhoneReasons.Contains(value) ? value : null,
            "override_reason" => OverrideReasons.Contains(value) ? value : null,
            // A corrected time of triage or arrival. The offset must be sent: "10:05" alone is ambiguous.
            "triaged_at" or "received_at" or "arrived_at" => value is not null && Offset().IsMatch(value) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                && at <= now && at > now.AddYears(-5) ? at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : null,
            _ => null,
        };
    }
}
