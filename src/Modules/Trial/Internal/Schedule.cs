namespace TriageHub.Modules.Trial.Internal;

/// <summary>
/// One planned stepped-wedge period of a site (data model <c>site_mode_period</c>; the S11 trial-control columns such as
/// the actual switch and the lock come with S11 in Phase 2). Read only for the app role.
/// </summary>
internal sealed class SiteModePeriod
{
    public Guid SiteId { get; init; }

    public int PeriodIndex { get; init; }

    /// <summary>control, transition, triagehub or training.</summary>
    public required string PlannedMode { get; init; }

    public DateOnly PlannedStartsOn { get; init; }

    public DateOnly PlannedEndsOn { get; init; }

    public bool IsSynthetic { get; init; }
}

/// <summary>
/// One closed day at one site for the S8 overview: counts, and door-to-triage as a whole-minute histogram so the medians
/// of any run of days combine exactly. Aggregates only, no patient rows. Read only for the app role.
/// </summary>
internal sealed class SiteDaySummary
{
    public Guid SiteId { get; init; }

    public DateOnly Day { get; init; }

    /// <summary>The planned mode; null when no period of the plan covers the day.</summary>
    public string? SiteMode { get; init; }

    public int Arrivals { get; init; }

    public int Triaged { get; init; }

    /// <summary>Arrivals with the five vital signs of the analysis plan at the first triage; a brought-dead patient needs none.</summary>
    public int Complete { get; init; }

    public int RetriageDue { get; init; }

    public int RetriageOnTime { get; init; }

    public required int[] DoorToTriageMinutes { get; init; }

    public bool IsSynthetic { get; init; }

    /// <summary>Counted from the visits by the nightly job, which replaces only such rows; false for generated history.</summary>
    public bool IsCounted { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}
