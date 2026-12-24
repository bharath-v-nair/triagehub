namespace TriageHub.Modules.Audit.Contracts;

/// <param name="Status"><c>ok</c>, <c>broken</c> (the log or its chain was changed), or <c>unknown</c> (never or not lately checked).</param>
public sealed record AuditChainStatus(string Status, DateTimeOffset? CheckedAt);

/// <summary>The hash chain over the audit log (ADR 0038), for the ops view.</summary>
public interface IAuditChain
{
    Task<AuditChainStatus> StatusAsync(CancellationToken cancellationToken);
}
