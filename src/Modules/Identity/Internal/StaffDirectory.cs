using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

internal sealed class StaffDirectory(IdentityDbContext db) : IStaffDirectory
{
    public Task<bool> HoldsRoleAtSiteAsync(Guid staffId, Guid siteId, CancellationToken cancellationToken) =>
        db.StaffRoles.AsNoTracking().AnyAsync(r => r.StaffId == staffId && r.SiteId == siteId, cancellationToken);
}
