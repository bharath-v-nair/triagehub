namespace TriageHub.Modules.Trial.Contracts;

/// <summary>The days a site triages on paper: from the start of its control period to the day before its switch.</summary>
public sealed record PaperPeriod(DateOnly From, DateOnly To)
{
    public bool Has(DateOnly day) => day >= From && day <= To;
}

public interface IPaperPeriods
{
    /// <summary>The site's paper period by trial control (ADR 0034): the approved actual switch, or the plan now while none is recorded. Null without a control period.</summary>
    Task<PaperPeriod?> ForSiteAsync(Guid siteId, CancellationToken cancellationToken);

    /// <summary>The paper period of every site that has one, by the same rule.</summary>
    Task<IReadOnlyDictionary<Guid, PaperPeriod>> AllAsync(CancellationToken cancellationToken);
}
