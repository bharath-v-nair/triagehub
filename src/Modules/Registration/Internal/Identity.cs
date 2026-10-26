using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Npgsql;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Registration.Internal;

internal sealed record NewPatientRequest(
    string? Name, string? Sex, DateOnly? BirthDate, int? AgeEstimateYears, string? Phone, string? Address, string? IdentifyingMarks, string? Uhid);

/// <summary>Proof that the caller holds an exact UHID or full phone for a patient of another site (ADR 0015 B9).</summary>
internal sealed record ExactLookup(string? Uhid, string? Phone);

/// <summary>A cross-site match from the security-definer function: masked fields only.</summary>
internal sealed record MaskedMatch(Guid Id, string Initials, string Sex, int AgeYears, bool IsUnknown, bool HasPhone, bool HasAddress)
{
    public string AgeBand => $"{AgeYears / 10 * 10}-{(AgeYears / 10 * 10) + 9}";
}

internal static partial class Identity
{
    public static readonly string[] Sexes = ["male", "female", "other"];
    public static readonly string[] SkipReasons = ["no_phone", "unconscious", "refused", "not_known"];
    public static readonly string[] Modes = ["walk_in", "ambulance", "referral", "police", "other"];
    public static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    public static DateOnly IstDay(DateTimeOffset time) => DateOnly.FromDateTime(time.ToOffset(Ist).DateTime);

    public static int AgeYears(Patient patient, DateOnly today) => patient.BirthDate is { } born
        ? today.Year - born.Year - (today < born.AddYears(today.Year - born.Year) ? 1 : 0)
        : patient.AgeEstimateYears ?? 0;

    /// <summary>The name, or "Unknown male ~40" for an unknown patient (ADR 0017).</summary>
    public static string Label(Patient patient, DateOnly today) =>
        patient.IsUnknown ? $"Unknown {patient.Sex} ~{AgeYears(patient, today)}" : patient.Name ?? "";

    public static bool Blank(string? text) => string.IsNullOrWhiteSpace(text);

    /// <summary>The last ten digits of a phone number written with or without +91, spaces or dashes; null if fewer than ten digits.</summary>
    public static string? Phone10(string? text)
    {
        var digits = new string((text ?? "").Where(char.IsDigit).ToArray());
        return digits.Length >= 10 ? digits[^10..] : null;
    }

    /// <summary>Whether a search text could be a whole UHID or phone number, so an exact (cross-site, audited) lookup is worth trying.</summary>
    public static bool LooksExact(string query) => Phone10(query) is not null || UhidShape().IsMatch(query);

    /// <summary>Age and sex are always present (the rules engine treats a missing age as adult); a known patient has a name.</summary>
    public static string? Validate(NewPatientRequest? patient, bool unknown, DateOnly today)
    {
        if (patient is null || patient.Sex is null || !Sexes.Contains(patient.Sex))
        {
            return "Sex is required (male, female or other; estimate it for an unknown patient)";
        }

        if (!unknown && Blank(patient.Name))
        {
            return "Name is required unless the patient is unknown";
        }

        if (patient.AgeEstimateYears is < 0 or > 120)
        {
            return "Estimated age must be 0 to 120 years";
        }

        var hasAge = unknown
            ? patient.AgeEstimateYears is >= 0 and <= 120
            : patient.AgeEstimateYears is >= 0 and <= 120 || (patient.BirthDate is { } born && born <= today && born >= today.AddYears(-120));
        if (!hasAge)
        {
            return unknown ? "An unknown patient needs an estimated age" : "Age is required (birth date or estimated age, 0 to 120 years)";
        }

        return patient.Name?.Length > 200 || patient.Phone?.Length > 30 || patient.Address?.Length > 500 || patient.IdentifyingMarks?.Length > 500 || patient.Uhid?.Length > 40
            ? "A value is too long"
            : null;
    }

    public static async Task<IReadOnlyList<MaskedMatch>> ExactAsync(RequestTransaction transaction, string? uhid, string? phone10, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand(
            "select id, initials, sex, age_years, is_unknown, has_phone, has_address from registration.find_patient_exact($1, $2)",
            new NpgsqlParameter { Value = (object?)uhid ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
            new NpgsqlParameter { Value = (object?)phone10 ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var matches = new List<MaskedMatch>();
        while (await reader.ReadAsync(cancel))
        {
            matches.Add(new MaskedMatch(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.GetBoolean(6)));
        }

        return matches;
    }

    /// <summary>Every exact lookup is audited, wherever it happens: one row per match, or one row for none; never the key (ADR 0015 B9).</summary>
    public static async Task<IReadOnlyList<MaskedMatch>> AuditedExactAsync(
        RequestTransaction transaction, AuditWriter audit, Guid siteId, string? uhid, string? phone10, CancellationToken cancel)
    {
        var matches = await ExactAsync(transaction, uhid, phone10, cancel);
        await audit.WriteAsync(ExactLookupRows(siteId, matches), cancel);
        return matches;
    }

    public static IReadOnlyCollection<AuditEntry> ExactLookupRows(Guid siteId, IReadOnlyCollection<MaskedMatch> matches) => matches.Count == 0
        ? [new AuditEntry("patient.exact_lookup", "registration.patient", null, siteId, null, new JsonObject { ["matches"] = 0 })]
        : [.. matches.Select(m => new AuditEntry("patient.exact_lookup", "registration.patient", m.Id.ToString(), siteId, null, new JsonObject { ["matches"] = 1 }))];

    [GeneratedRegex("^(?=.*[0-9])[A-Za-z0-9][A-Za-z0-9-]{4,39}$")]
    private static partial Regex UhidShape();
}
