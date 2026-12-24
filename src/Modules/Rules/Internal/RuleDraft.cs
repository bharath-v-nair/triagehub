namespace TriageHub.Modules.Rules.Internal;

/// <summary>
/// A rule version being written (ADR 0035). It is no rule version yet: no device can suggest from it and no site can roll it
/// out. Publishing copies it to <c>rules.rule_version</c> through <c>rules.publish_draft</c>, the only way a runtime role adds one.
/// </summary>
internal sealed class RuleDraft
{
    public const string Editing = "editing";
    public const string Submitted = "submitted";

    /// <summary>The id the published version keeps.</summary>
    public Guid Id { get; init; }

    public Guid BasedOn { get; init; }

    public int VersionNo { get; init; }

    public required string Definition { get; set; }

    /// <summary>Why each rule changed: rule id → reason.</summary>
    public required string Reasons { get; set; }

    /// <summary>Golden cases whose expected result this version changes on purpose: case id → <see cref="ExpectedResult"/>.</summary>
    public required string Expected { get; set; }

    /// <summary>editing, submitted, published or discarded.</summary>
    public required string Status { get; set; }

    public Guid AuthorId { get; init; }

    public required string AuthorName { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Goes up with each change (by the table's trigger), so a sign-off names what was read.</summary>
    public int Revision { get; init; } = 1;

    /// <summary>What the reviewer asked for when the draft came back.</summary>
    public string? ReturnNote { get; set; }

    public Guid? SignedBy { get; init; }

    public string? SignedByName { get; init; }

    public DateTimeOffset? SignedAt { get; init; }

    /// <summary>Golden cases the server ran, all green, at the sign-off.</summary>
    public int? GoldenCases { get; init; }
}

/// <summary>A golden case's result that a version changes on purpose, and why.</summary>
internal sealed record ExpectedResult(
    string Suggestion, IReadOnlyList<string> FiredRules, IReadOnlyList<string>? ScreenItems, IReadOnlyList<string>? Alerts, string Reason);
