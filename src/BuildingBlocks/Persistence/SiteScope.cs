namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>
/// Which rows a transaction may see (ADR 0006, ADR 0015 S7). Applied with <c>SET LOCAL</c>, so it ends with the transaction.
/// With no scope applied, every site-scoped table returns no rows and accepts no writes.
/// </summary>
public sealed record SiteScope
{
    private SiteScope(string kind, Guid? siteId)
    {
        Kind = kind;
        SiteId = siteId;
    }

    /// <summary>The value of <c>app.scope</c>: <c>site</c>, <c>all</c> or <c>system</c>.</summary>
    public string Kind { get; }

    /// <summary>The value of <c>app.site_id</c>; only for a site scope.</summary>
    public Guid? SiteId { get; }

    /// <summary>Site staff: one site's rows, read and write.</summary>
    public static SiteScope Site(Guid siteId) => siteId == Guid.Empty
        ? throw new ArgumentException("A site scope needs a site.", nameof(siteId))
        : new SiteScope("site", siteId);

    /// <summary>Central roles: every site's rows, read only.</summary>
    public static SiteScope AllSites { get; } = new("all", null);

    /// <summary>Pre-scope lookups and background jobs; the policies honour it only for the system role.</summary>
    public static SiteScope System { get; } = new("system", null);
}
