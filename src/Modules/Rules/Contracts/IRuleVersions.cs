namespace TriageHub.Modules.Rules.Contracts;

/// <param name="Definition">The rule version JSON the evaluator takes (<c>rules/v1/rule-set.json</c> shape).</param>
/// <param name="RetriageMinutes">Re-triage interval per zone (<c>red</c>, <c>yellow</c>, <c>green</c>; ADR 0007).</param>
public sealed record RuleVersionInfo(Guid Id, int VersionNo, string Definition, IReadOnlyDictionary<string, int> RetriageMinutes);

/// <summary>Published rule versions and the per-site rollout (ADR 0007: versions are immutable; rollout per site with an effective-from time).</summary>
public interface IRuleVersions
{
    /// <summary>A published or retired version; null for an unknown id or a draft.</summary>
    Task<RuleVersionInfo?> FindAsync(Guid ruleVersionId, CancellationToken cancellationToken);

    /// <summary>The version rolled out to the site with the latest <c>effective_from</c> at or before <paramref name="at"/>.</summary>
    Task<RuleVersionInfo?> InEffectAsync(Guid siteId, DateTimeOffset at, CancellationToken cancellationToken);
}
