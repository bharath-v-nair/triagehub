namespace TriageHub.Modules.Trial.Internal.Readiness;

/// <summary>"This hospital is ready", or not, in a person's name (ADR 0043). The newest row counts; none is edited or removed.</summary>
internal sealed class ReadinessDecision
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public bool Ready { get; init; }

    /// <summary>The facts still open when it was recorded, as the server saw them: people, devices, training, network.</summary>
    public required string[] OpenFacts { get; init; }

    /// <summary>Required when "ready" is recorded with a fact open.</summary>
    public string? Note { get; init; }

    public Guid DecidedBy { get; init; }

    public required string DecidedByName { get; init; }

    public DateTimeOffset DecidedAt { get; init; }
}
