using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// ADR 0023: raising a zone needs no reason; lowering needs a reason code; only a Doctor may lower Red. "Incomplete" counts as
/// Yellow. Nothing here rejects a triage: a missing or unknown reason is kept as <c>other</c> and flagged, and a Nurse's
/// lowering of Red is stored as entered while the board zone stays Red (fail safe).
/// </summary>
internal static class ZoneLowering
{
    public const string RedLoweredWithoutDoctor = "red_lowered_without_doctor";
    public const string ReasonMissing = "override_reason_missing";
    public const string NoteMissing = "override_note_missing";
    public const string Other = LoweringReasons.Other;

    /// <summary>The lowering reasons, one list for the API, the form and the reports.</summary>
    public static readonly IReadOnlyList<string> ReasonCodes = LoweringReasons.Codes;

    /// <summary>Reasons that need a note (ADR 0023 §4); without one the triage is kept and flagged.</summary>
    private static readonly string[] NoteRequired = ["clinical_judgement", Other];

    /// <summary>The form's reason labels before ADR 0023, sent joined as "Label: note"; "Other" sent the note alone.</summary>
    private static readonly (string Label, string Code)[] Legacy =
        [("Re-measured", "remeasured_normal"), ("Known baseline", "normal_for_patient"), ("Clinical judgement", "clinical_judgement")];

    private static int Rank(string? zone) => ServerEvaluation.Rank(zone == "incomplete" ? "yellow" : zone);

    /// <summary>Also written in SQL in <see cref="LoweringCounts"/>: change both together.</summary>
    public static bool IsLowering(string suggested, string confirmed) => Rank(confirmed) < Rank(suggested);

    /// <summary>The zone every board and list uses: Red when a Nurse lowered Red, else the confirmed zone.</summary>
    public static string BoardZone(TriageRecord triage) =>
        triage.ValidationFlags.Contains(RedLoweredWithoutDoctor) ? "red" : triage.ConfirmedZone;

    /// <summary>
    /// The reason stored for this triage, adding flags as needed. Raising or keeping the zone stores no reason. An older app's
    /// joined text is split into a code and a note.
    /// </summary>
    public static (string? Code, string? Note) Decide(
        string suggested, string confirmed, string role, string? code, string? note, string? legacyReason, List<string> flags)
    {
        if (!IsLowering(suggested, confirmed))
        {
            return (null, null);
        }

        if (suggested == "red" && role != "Doctor")
        {
            flags.Add(RedLoweredWithoutDoctor);
        }

        var cleanNote = Clean(note);
        (string Code, string? Note) reason;
        if (code is not null && ReasonCodes.Contains(code))
        {
            reason = (code, cleanNote);
        }
        else if (code is null && FromLegacy(legacyReason) is { } mapped)
        {
            reason = (mapped.Code, mapped.Note ?? cleanNote);
        }
        else
        {
            flags.Add(ReasonMissing);
            return (Other, cleanNote ?? Clean(legacyReason));
        }

        if (NoteRequired.Contains(reason.Code) && reason.Note is null)
        {
            flags.Add(NoteMissing);
        }

        return reason;
    }

    /// <summary>
    /// The reason a lowered triage counts under in a report: its code, else an older app's joined text mapped as on receipt
    /// (ADR 0023 §7), else <c>other</c>.
    /// </summary>
    public static string ReasonOf(string? code, string? legacyReason) =>
        code is not null && ReasonCodes.Contains(code) ? code : FromLegacy(legacyReason)?.Code ?? Other;

    private static (string Code, string? Note)? FromLegacy(string? text)
    {
        if (Clean(text) is not { } reason)
        {
            return null;
        }

        foreach (var (label, code) in Legacy)
        {
            if (reason == label)
            {
                return (code, null);
            }

            if (reason.StartsWith(label + ":", StringComparison.Ordinal))
            {
                return (code, Clean(reason[(label.Length + 1)..]));
            }
        }

        return (Other, reason);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
