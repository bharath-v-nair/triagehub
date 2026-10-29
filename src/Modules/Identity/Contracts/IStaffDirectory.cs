namespace TriageHub.Modules.Identity.Contracts;

/// <summary>Staff as other modules may check them: ids only, no names.</summary>
public interface IStaffDirectory
{
    /// <summary>True when the staff member holds any role at this site (under a site scope RLS shows only that site's roles).</summary>
    Task<bool> HoldsRoleAtSiteAsync(Guid staffId, Guid siteId, CancellationToken cancellationToken);
}
