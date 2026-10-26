namespace TriageHub.Modules.Triage.Contracts;

/// <summary>The 30 s re-triage due check (LLD §4.3, §5); the host runs it, tests call it directly.</summary>
public interface IRetriageDueChecker
{
    /// <summary>Emits one <c>RetriageDue</c> change per open arrival and due time that is within 5 minutes or past; returns how many.</summary>
    Task<int> CheckOnceAsync(CancellationToken cancellationToken);
}
