namespace TriageHub.Modules.Registration.Internal;

/// <summary>One person across sites; real, or an unknown patient with an estimated age and sex (ADR 0017). Age and sex are always present.</summary>
internal sealed class Patient
{
    public Guid Id { get; init; }

    /// <summary>Null = "UHID pending". TriageHub never issues one.</summary>
    public string? Uhid { get; set; }

    public string? UhidSource { get; set; }

    public string? Name { get; set; }

    public required string Sex { get; init; }

    public DateOnly? BirthDate { get; init; }

    public int? AgeEstimateYears { get; init; }

    public string? Phone { get; set; }

    public string? Address { get; set; }

    public bool IsUnknown { get; init; }

    public string? IdentifyingMarks { get; init; }

    public DateTimeOffset? LinkedAt { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }
}

internal sealed class Arrival
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public Guid PatientId { get; set; }

    public required string Token { get; init; }

    /// <summary>The IST day of registration: the token is unique within site and day.</summary>
    public DateOnly TokenDay { get; init; }

    public DateTimeOffset ArrivedAt { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public required string ModeOfArrival { get; init; }

    public bool BroughtDeadFlag { get; init; }

    public string? PhoneSkipReason { get; init; }

    public string? AddressSkipReason { get; init; }

    public string? BroughtByName { get; init; }

    public string? BroughtByRelation { get; init; }

    public string? GuardianName { get; init; }

    public string? GuardianRelation { get; init; }

    public string[] ValidationFlags { get; init; } = [];

    /// <summary>Bumps only on user-edited fields (here: the patient link), never on derived clinical state (ADR 0015 B7).</summary>
    public int Version { get; set; }

    public bool IsSynthetic { get; init; }

    public bool IsTraining { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }
}

/// <summary>Unknown to known: both patient ids and the arrivals that moved, so the link can be reversed (ADR 0017).</summary>
internal sealed class PatientIdentityLink
{
    public Guid Id { get; init; }

    public Guid UnknownPatientId { get; init; }

    public Guid KnownPatientId { get; init; }

    public Guid[] ArrivalIds { get; init; } = [];

    public Guid LinkedBy { get; init; }

    public DateTimeOffset LinkedAt { get; init; }

    public string? Reason { get; init; }

    /// <summary>Null until step 1.3b signs commands.</summary>
    public string? Signature { get; init; }

    public DateTimeOffset? ReversedAt { get; set; }

    public Guid? ReversedBy { get; set; }

    public string? ReverseReason { get; set; }
}

/// <summary>The last online token number issued at a site on an IST day (ADR 0015 B4). Written only with raw SQL, atomically.</summary>
internal sealed class TokenCounter
{
    public Guid SiteId { get; init; }

    public DateOnly Day { get; init; }

    public int LastNo { get; init; }
}
