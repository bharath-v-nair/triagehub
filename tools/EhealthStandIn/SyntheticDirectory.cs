using System.Text.Json.Nodes;

namespace TriageHub.EhealthStandIn;

/// <summary>One synthetic person in the stand-in's directory. The age is fixed; the birth date is worked out from it each day.</summary>
public sealed record SyntheticPerson(string Uhid, string Name, string Gender, int AgeYears, string? Phone);

/// <summary>
/// The stand-in's patient directory (ADR 0008: synthetic only). Fictional names; phones are "00000 " and five digits,
/// which no Indian number is. The first three match TriageHub's in-process fake, so one contract suite runs against both.
/// A person's phone uses their own UHID digit, so a UHID typed into search never matches someone else by phone.
/// </summary>
public static class SyntheticDirectory
{
    public const string UhidSystem = "urn:ehealth-kerala:uhid";
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    public static readonly IReadOnlyList<SyntheticPerson> People =
    [
        new("SYN-KL-0001", "Meenakshi Varma", "female", 34, "00000 11111"),
        new("SYN-KL-0002", "Gopan Nambiar", "male", 61, "00000 22222"),
        new("SYN-KL-0003", "Anil Kurup", "male", 45, "00000 33333"),
        new("SYN-KL-0004", "Fathima Beevi", "female", 52, "00000 44444"),
        new("SYN-KL-0005", "Joseph Mathew", "male", 70, "00000 55555"),
        new("SYN-KL-0006", "Sreeja Nair", "female", 29, "00000 66666"),
        new("SYN-KL-0007", "Lakshmi Pillai", "female", 27, "00000 77777"),
        new("SYN-KL-0008", "Abdul Rasheed", "male", 38, "00000 88888"),
        new("SYN-KL-0009", "Thankamma Kurian", "female", 81, null),
        new("SYN-KL-0010", "Arjun Menon", "male", 8, null),
    ];

    /// <summary>The fake's matching rule: exact UHID, part of a name, or four or more digits found in a phone.</summary>
    public static IEnumerable<SyntheticPerson> Search(string text)
    {
        var digits = new string(text.Where(char.IsDigit).ToArray());
        return People.Where(p =>
            p.Uhid.Equals(text, StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
            || (digits.Length >= 4 && p.Phone is not null && new string(p.Phone.Where(char.IsDigit).ToArray()).Contains(digits, StringComparison.Ordinal)));
    }

    public static SyntheticPerson? Find(string uhid) => People.FirstOrDefault(p => p.Uhid.Equals(uhid, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A FHIR R4 Patient. The birth date is a day before the birthday that gives today's age, so the age a client works out
    /// stays the listed one even if its clock is a day off.
    /// </summary>
    public static JsonObject Patient(SyntheticPerson person, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.ToOffset(Ist).DateTime);
        var patient = new JsonObject
        {
            ["resourceType"] = "Patient",
            ["id"] = person.Uhid,
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = UhidSystem, ["value"] = person.Uhid }),
            ["name"] = new JsonArray(new JsonObject { ["text"] = person.Name }),
            ["gender"] = person.Gender,
            ["birthDate"] = today.AddYears(-person.AgeYears).AddDays(-1).ToString("yyyy-MM-dd"),
        };
        if (person.Phone is not null)
        {
            patient["telecom"] = new JsonArray(new JsonObject { ["system"] = "phone", ["value"] = person.Phone });
        }

        return patient;
    }
}
