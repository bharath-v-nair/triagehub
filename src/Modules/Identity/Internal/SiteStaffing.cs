using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

internal sealed class SiteStaffing(IdentityDbContext db, TimeProvider time) : ISiteStaffing
{
    public async Task<IReadOnlyList<SiteStaff>> ListAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var rows = await db.StaffRoles.AsNoTracking()
            .Where(r => r.SiteId != null && r.ValidFrom <= now && (r.ValidTo == null || r.ValidTo > now))
            .Join(db.Staff.Where(s => s.IsActive), r => r.StaffId, s => s.Id, (r, s) => new { s.Id, s.DisplayName, r.Role, SiteId = r.SiteId!.Value })
            .Distinct().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.DisplayName, StringComparer.Ordinal).Select(r => new SiteStaff(r.Id, r.DisplayName, r.Role, r.SiteId))];
    }
}
