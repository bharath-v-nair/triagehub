namespace TriageHub.Modules.Trial.Internal.Practice;

/// <summary>One practice triage of a made-up patient (ADR 0043). Append-only; it points at no arrival, patient or triage.</summary>
internal sealed class PracticeAttempt
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public Guid StaffId { get; init; }

    public required string CaseId { get; init; }

    public DateTimeOffset At { get; init; }

    public Guid RuleVersionId { get; init; }

    public required string ExpectedZone { get; init; }

    public required string ChosenZone { get; init; }

    /// <summary>The fields entered differently from the case; empty when all were right.</summary>
    public required string[] WrongFields { get; init; }

    public bool Passed { get; init; }
}

/// <summary>One connection check, run on a device at the hospital (ADR 0043). Append-only.</summary>
internal sealed class NetworkCheck
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public Guid DeviceId { get; init; }

    public Guid StaffId { get; init; }

    public DateTimeOffset At { get; init; }

    public int Sent { get; init; }

    public int Failed { get; init; }

    /// <summary>95th percentile of the answered requests; null when none was answered.</summary>
    public int? P95Ms { get; init; }

    public bool Passed { get; init; }
}
