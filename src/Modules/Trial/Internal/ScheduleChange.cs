namespace TriageHub.Modules.Trial.Internal;

/// <summary>
/// One request to move a site's planned switch date, or to record the day the site really switched (ADR 0034). It counts
/// only once a second person approves it. The plan the study started with (<see cref="SiteModePeriod"/>) is never edited.
/// </summary>
internal sealed class ScheduleChange
{
    public const string Plan = "plan";
    public const string Actual = "actual";
    public const string Pending = "pending";
    public const string Approved = "approved";

    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    /// <summary><c>plan</c>: a new planned switch date. <c>actual</c>: the day the site switched.</summary>
    public required string Kind { get; init; }

    /// <summary>The date in force when the change was asked for; null for a first actual switch.</summary>
    public DateOnly? FromDate { get; init; }

    public DateOnly ToDate { get; init; }

    public required string ReasonCode { get; init; }

    public string? Note { get; init; }

    public Guid RequestedBy { get; init; }

    public required string RequestedByName { get; init; }

    public DateTimeOffset RequestedAt { get; init; }

    /// <summary><c>pending</c>, <c>approved</c>, <c>rejected</c>, or <c>withdrawn</c> by the person who asked.</summary>
    public required string Status { get; init; }

    public Guid? DecidedBy { get; init; }

    public string? DecidedByName { get; init; }

    public DateTimeOffset? DecidedAt { get; init; }
}
