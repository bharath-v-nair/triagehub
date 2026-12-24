using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TriageHub.Modules.Paper.Internal;

/// <summary>
/// What one paper form says. A blank field is null and is not stored. The type is the whole list of what can be stored: a name,
/// a phone number or any other text in a request has no place to go (ADR 0045).
/// </summary>
/// <param name="Day">The day of the visit; the trial period is judged by it.</param>
/// <param name="ArrivedAt">From the hospital's register: the G.O. form has only the time of examination.</param>
/// <param name="NameBlank">The form has no name: the patient was not known.</param>
/// <param name="Ticked">The boxes ticked on the form (<see cref="FormItems"/>).</param>
/// <param name="Zone">The zone as written.</param>
internal sealed record PaperValues(
    DateOnly? Day, DateTimeOffset? ArrivedAt, DateTimeOffset? ExaminedAt, int? AgeMonths, string? Sex, bool? NameBlank, string? ModeOfArrival,
    int? RespiratoryRate, int? Spo2, int? HeartRate, int? SystolicBp, int? DiastolicBp, string? Avpu, int? Gcs, int? SingleBreathCount,
    decimal? TemperatureC, int? GrbsMgDl, IReadOnlyList<string>? Ticked, string? Zone,
    DateTimeOffset? FirstDoctorAt, string? Disposition, DateTimeOffset? DispositionAt)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static readonly string[] Sexes = ["male", "female", "other"];
    private static readonly string[] Arrivals = ["walk_in", "ambulance", "referral", "police", "other"];
    private static readonly string[] Avpus = ["alert", "voice", "pain", "unresponsive"];
    private static readonly string[] Zones = ["red", "yellow", "green"];

    private static readonly string[] Dispositions =
        ["admitted_ward", "admitted_icu", "discharged", "referred_higher_centre", "lama_dama", "absconded", "died_in_ed", "brought_dead", "sent_to_op_fast_track"];

    /// <summary>The form shows a triage: a zone, a time of examination or any finding.</summary>
    [JsonIgnore]
    public bool Triaged => Zone is not null || ExaminedAt is not null || Ticked is not null || Avpu is not null || Vitals.Any(v => v is not null);

    private IEnumerable<decimal?> Vitals => [RespiratoryRate, Spo2, HeartRate, SystolicBp, DiastolicBp, Gcs, SingleBreathCount, TemperatureC, GrbsMgDl];

    /// <summary>One form of the same content: times in UTC, ticks in order without repeats, "not ticked" as blank.</summary>
    public PaperValues Normal() => this with
    {
        ArrivedAt = ArrivedAt?.ToUniversalTime(),
        ExaminedAt = ExaminedAt?.ToUniversalTime(),
        FirstDoctorAt = FirstDoctorAt?.ToUniversalTime(),
        DispositionAt = DispositionAt?.ToUniversalTime(),
        TemperatureC = TemperatureC is { } t ? decimal.Parse(t.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture) : null,
        NameBlank = NameBlank is true ? true : null,
        Ticked = Ticked is { Count: > 0 } ? [.. Ticked.Distinct().Order(StringComparer.Ordinal)] : null,
    };

    /// <summary>What cannot be stored at all, or null. A strange value that is on the paper is kept: the data checks find it.</summary>
    public string? Problem(DateTimeOffset now)
    {
        if (Day is null)
        {
            return "The form needs its date";
        }

        if (Day > IstDay(now))
        {
            return "The date of the form is in the future";
        }

        if (new[] { ArrivedAt, ExaminedAt, FirstDoctorAt, DispositionAt }.Any(t => t > now))
        {
            return "A time on the form is in the future";
        }

        // The trial period is judged by the day, so the clinical times must belong to that day. Their order is not checked here: the data checks do that.
        if (Outside(ArrivedAt, 0) || Outside(ExaminedAt, 1) || Outside(FirstDoctorAt, 7) || Outside(DispositionAt, 30))
        {
            return "A time on the form does not belong to its date";
        }

        if (Vitals.Any(v => v is < 0 or > 999) || AgeMonths is < 0 or > 1560)
        {
            return "A number is out of range";
        }

        return Unknown(Sex, Sexes) || Unknown(ModeOfArrival, Arrivals) || Unknown(Avpu, Avpus) || Unknown(Zone, Zones) || Unknown(Disposition, Dispositions)
            || Ticked?.Any(t => !FormItems.All.Contains(t)) == true
            ? "A choice is not on the form" : null;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static PaperValues FromJson(string json) => JsonSerializer.Deserialize<PaperValues>(json, Json)!;

    public string Hash() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ToJson())));

    /// <summary>The names of the fields in which two normal forms differ.</summary>
    public static string[] Differences(PaperValues first, PaperValues second)
    {
        var (a, b) = (JsonSerializer.SerializeToNode(first, Json)!.AsObject(), JsonSerializer.SerializeToNode(second, Json)!.AsObject());
        return [.. a.Select(p => p.Key).Union(b.Select(p => p.Key)).Where(name => !JsonNode.DeepEquals(a[name], b[name])).Order(StringComparer.Ordinal)];
    }

    private bool Outside(DateTimeOffset? at, int daysAfter) => at is { } time && (IstDay(time) < Day || IstDay(time) > Day!.Value.AddDays(daysAfter));

    private static DateOnly IstDay(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(new TimeSpan(5, 30, 0)).DateTime);

    private static bool Unknown(string? value, string[] allowed) => value is not null && !allowed.Contains(value);
}
