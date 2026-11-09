namespace TriageHub.Modules.Trial.Contracts;

/// <summary>A trial site by its public facts: code and name.</summary>
public sealed record SiteRef(Guid Id, string Code, string Name);

public interface ISiteDirectory
{
    /// <summary>Every site, by code. Sites are public trial facts, so this list is not site-scoped.</summary>
    Task<IReadOnlyList<SiteRef>> ListAsync(CancellationToken cancellationToken);
}
