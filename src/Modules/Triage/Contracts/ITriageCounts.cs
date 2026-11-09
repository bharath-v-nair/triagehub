namespace TriageHub.Modules.Triage.Contracts;

/// <summary>Counts for the ops view (S7); no arrival, patient or staff ids.</summary>
public interface ITriageCounts
{
    /// <summary>
    /// Triages received since <paramref name="since"/> whose server re-evaluation disagreed with the device (LLD §4.2): a sign of a
    /// stale rule bundle on a device. Through the request's site scope.
    /// </summary>
    Task<int> RuleMismatchesSinceAsync(DateTimeOffset since, CancellationToken cancellationToken);
}
