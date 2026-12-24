namespace TriageHub.Synthetic;

public sealed record SyntheticPatient(
    Guid Id, string? Uhid, string? Name, string Sex, DateOnly? BirthDate, int? AgeEstimateYears, string? Phone, string? Address,
    bool IsUnknown, string? IdentifyingMarks, DateTimeOffset CreatedAt);

/// <param name="Inputs">The device's Triage Format answers (JSON).</param>
/// <param name="Result">The evaluator's output for <see cref="Inputs"/> under rule version 1 (stored as the server result).</param>
public sealed record SyntheticTriage(
    Guid Id, DateTimeOffset PerformedAt, DateTimeOffset ReceivedAt, Guid TriagedBy, string Inputs, string[] Flags,
    string Suggested, IReadOnlyList<string> FiredRules, string Confirmed, string? OverrideReason, string Result, bool Offline, InputPath Path)
{
    /// <summary>1 for the arrival's first triage; re-triages count up from 2.</summary>
    public int Seq { get; init; } = 1;

    /// <summary>The ADR 0023 lowering reason when the nurse confirmed a less urgent zone than suggested; null otherwise.</summary>
    public string? OverrideReasonCode { get; init; }

    /// <summary>The note that <c>clinical_judgement</c> and <c>other</c> need (ADR 0023 §4).</summary>
    public string? OverrideNote { get; init; }

    /// <summary>The clinical "Triaged at" time; the time it was entered (<see cref="PerformedAt"/>) unless set back for a late entry.</summary>
    public DateTimeOffset ClinicalAt
    {
        get => _clinicalAt ?? PerformedAt;
        init => _clinicalAt = value;
    }

    /// <summary>When the next triage is due: 60 minutes for Green, else 15.</summary>
    public DateTimeOffset NextDueAt => ClinicalAt.AddMinutes(Confirmed == "green" ? 60 : 15);

    /// <summary>A note on the triage, such as the reason for a late entry.</summary>
    public string? Remark { get; init; }

    private readonly DateTimeOffset? _clinicalAt;
}

public sealed record SyntheticDisposition(string Kind, DateTimeOffset At, Guid DoctorId);

/// <param name="TokenNo">The day's token number in generation order; the loaders take the real number from the site's token counter.</param>
/// <param name="SiteMode">Trial period at arrival time (stepped wedge): control or triagehub.</param>
public sealed record SyntheticArrival(
    Guid Id, int SiteNo, SyntheticPatient Patient, bool NewPatient, int TokenNo, DateOnly TokenDay, DateTimeOffset ArrivedAt,
    string Mode, bool BroughtDead, string? PhoneSkipReason, string? AddressSkipReason, string? GuardianName, string? GuardianRelation,
    string[] Flags, string SiteMode, SyntheticTriage? Triage, DateTimeOffset? FirstDoctorAt, SyntheticDisposition? Disposition)
{
    public Guid SiteId => Ids.Site(SiteNo);

    public string SiteCode => $"S{SiteNo:00}";

    public string Stage => Disposition is not null ? "closed" : FirstDoctorAt is not null ? "seen" : Triage is not null ? "triaged" : "registered";

    public string Status => Disposition is not null ? "closed"
        : BroughtDead ? "awaiting_death_confirmation"
        : FirstDoctorAt is not null ? "in_treatment" : "waiting";

    /// <summary>Black only through a doctor's death disposition (ADR 0015 B10); otherwise the confirmed zone of the triage.</summary>
    public string? Zone => Disposition?.Kind is "died_in_ed" or "brought_dead" ? "black" : Triage?.Confirmed;

    /// <summary>
    /// The doctor responsible for the patient at <paramref name="at"/>: once seen, a doctor of the shift on duty then. At each
    /// shift change the patient is handed to the incoming shift, so the board names a doctor who is still signed in.
    /// </summary>
    public Guid? ResponsibleDoctorAt(DateTimeOffset at) => FirstDoctorAt is { } seen ? Doctors.For(SiteNo, at > seen ? at : seen, Id) : null;

    public DateTimeOffset? NextRetriageDueAt => Disposition is null && Triage is { } t
        ? t.NextDueAt
        : null;

    /// <summary>Earlier versions of the triage kept beside <see cref="Triage"/>, such as the losing side of a sync conflict.</summary>
    public IReadOnlyList<SyntheticTriage> SupersededTriages { get; init; } = [];

    /// <summary>The same arrival with every time moved by <paramref name="map"/> (replay compresses a simulated day into a session).</summary>
    public SyntheticArrival Map(Func<DateTimeOffset, DateTimeOffset> map) => this with
    {
        Patient = Patient with { CreatedAt = map(Patient.CreatedAt) },
        ArrivedAt = map(ArrivedAt),
        Triage = Triage is null ? null : Triage with { PerformedAt = map(Triage.PerformedAt), ReceivedAt = map(Triage.ReceivedAt) },
        FirstDoctorAt = FirstDoctorAt is { } seen ? map(seen) : null,
        Disposition = Disposition is null ? null : Disposition with { At = map(Disposition.At) },
    };
}

/// <summary>One planted data-quality error (ADR 0008), listed in <c>manifest.json</c> so the data-quality screen can be scored.</summary>
public sealed record PlantedError(string Kind, Guid ArrivalId, Guid? TriageId, string Detail);

/// <summary>Fixed ids from the development seed (<c>deploy/db/seed/dev-seed.sql</c>).</summary>
public static class Ids
{
    public static Guid Site(int n) => Guid.Parse($"01930000-0000-7000-8000-{n:000000000000}");

    public static Guid Deo(int site) => Staff(site * 10 + 1);

    public static Guid Nurse(int site) => Staff(site * 10 + 2);

    public static Guid Doctor(int site) => Staff(site * 10 + 3);

    private static Guid Staff(int n) => Guid.Parse($"01930000-0001-7000-8000-{n:000000000000}");
}
