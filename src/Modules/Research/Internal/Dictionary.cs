namespace TriageHub.Modules.Research.Internal;

/// <summary>One column of the frozen visits file: how it is read from the frozen set (<c>f</c>) and what it means.</summary>
/// <param name="Sql">Fixed SQL that gives text.</param>
/// <param name="Values">The unit, the format or the allowed codes.</param>
internal sealed record Variable(string Name, string Sql, string Type, string Values, string Meaning);

/// <summary>
/// The data dictionary and codebook of a freeze (LLD phase 2 §6). The visits file is built from this list, so a column cannot be
/// in the file and missing from the dictionary.
/// </summary>
internal static class Dictionary
{
    private const string Codes = "code";
    private const string Time = "date and time";
    private const string TimeFormat = "YYYY-MM-DDThh:mm:ss+05:30, Indian time";
    private const string Zones = "red, yellow, green";

    public static readonly IReadOnlyList<Variable> Visits =
    [
        new("research_id", "f.research_id::text", "id", "random", "One visit. The same id in every freeze. It is not the hospital's number."),
        new("person_id", "f.person_id::text", "id", "random", "One registered person. Two visits with the same id are the same person."),
        new("site", "s.code", Codes, "S01 to S07", "Hospital"),
        new("day", "f.day::text", "date", "YYYY-MM-DD", "Day of arrival at the site"),
        new("week_start", "f.week_start::text", "date", "YYYY-MM-DD, a Monday", "Week of arrival"),
        Code("source", "app, paper", "app: recorded in TriageHub. paper: a form of the paper period, keyed in later. Paper has no re-triage, no phone number and no reason for a lowered zone"),
        Flag("entries_differ", "The form was entered twice, the entries differ and nobody has settled it. The values are those of the first entry"),
        At("arrived_at", "Arrival at the emergency department. Can be empty on a paper form"),
        new("period_index", "f.period_index::text", "number", "0 to 7", "Stepped-wedge period of the arrival day, by the planned schedule"),
        new("site_mode", "f.site_mode", Codes, "control, transition, triagehub, training", "What the site used in that period, by the planned schedule"),
        Code("mode_of_arrival", "walk_in, ambulance, referral, police, other", "How the patient came"),
        Code("sex", "male, female, other", "Sex as registered"),
        new("age_band", "f.age_band", Codes, "0-4, 5-9 … 85-89, 90+", "Age in years on the arrival day. Empty when unknown, or left out for privacy (see README)"),
        Flag("brought_dead", "The patient was dead on arrival"),
        Flag("unknown_patient", "Registered without a known identity"),
        Flag("phone_reason_missing", "No phone number, and no reason for that. Empty for a paper form: no phone number is keyed in, so it is not known. Leave paper out of any count or comparison"),
        At("triaged_at", "First triage, by clinical time, or the time the site corrected it to. Empty when not triaged (triage_count = 0), when a paper form has no time of examination, or when the site could not say the right time (resolved_checks has triage_before_arrival)"),
        At("received_at", "When the server received that triage. Later than triaged_at for a tablet that was offline. For a paper form: when it was keyed in"),
        Number("respiratory_rate", "breaths per minute", "Respiratory rate at first triage"),
        Number("spo2", "%", "Oxygen saturation at first triage"),
        Number("heart_rate", "beats per minute", "Heart rate at first triage"),
        Number("systolic_bp", "mmHg", "Systolic blood pressure at first triage"),
        Number("temperature_c", "°C", "Temperature at first triage"),
        Flag("temperature_not_measured", "The nurse marked the temperature as not measured"),
        Code("suggested_zone", $"{Zones}, incomplete", "Zone the rules gave at first triage"),
        Code("zone", Zones, "Zone the nurse or doctor confirmed at first triage"),
        Flag("override_reason_missing", "The zone was lowered and no reason was given. Empty for a paper form: it has no place for a reason, so it is not known if there was one. Leave paper out of any count or comparison of missing reasons"),
        Number("triage_count", "count", "Triages of this visit, the first one included. 0 = not triaged"),
        Number("retriage_due", "count", "Re-triages whose due time came while the patient was in the department. Empty when a due time was not stored, or the site corrected the time of the first triage"),
        Number("retriage_on_time", "count", "Of those, the ones done by the due time"),
        At("first_doctor_at", "First contact with a doctor. Empty when not yet at the refresh"),
        Code("disposition", "admitted_ward, admitted_icu, discharged, referred_higher_centre, lama_dama, absconded, died_in_ed, brought_dead, sent_to_op_fast_track",
            "How the visit ended. Empty when not yet at the refresh. lama_dama: left against medical advice"),
        At("disposition_at", "When the visit ended. Empty when not yet at the refresh"),
        Flag("duplicate_confirmed", "The site confirmed that this is a second registration of the same visit. Leave it out of an analysis"),
        new("resolved_checks", "array_to_string(f.resolved_checks, ';')", "list", "check codes, separated by ;", "Checks settled by a closed data query. The value may be corrected, or removed because the site could not confirm it"),
    ];

    private static Variable At(string name, string meaning) =>
        new(name, $"to_char(f.{name} at time zone 'Asia/Kolkata', 'YYYY-MM-DD\"T\"HH24:MI:SS') || '+05:30'", Time, TimeFormat, meaning);

    private static Variable Flag(string name, string meaning) => new(name, $"case f.{name} when true then '1' when false then '0' end", "yes or no", "1 = yes, 0 = no", meaning);

    private static Variable Number(string name, string unit, string meaning) => new(name, $"f.{name}::text", "number", unit, meaning);

    private static Variable Code(string name, string values, string meaning) => new(name, $"f.{name}", Codes, values, meaning);
}
