using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

internal sealed class DeviceStatusReader(IdentityDbContext db) : IDeviceStatusReader
{
    public async Task<IReadOnlyList<DeviceStatus>> ListAsync(CancellationToken cancellationToken) =>
        await db.Devices.AsNoTracking()
            .Where(d => d.RevokedAt == null)
            .OrderBy(d => d.SiteId).ThenBy(d => d.Label)
            .Select(d => new DeviceStatus(d.Id, d.SiteId, d.Kind, d.Label, d.LastSeenAt, d.SyncBacklog, d.SyncOldestAt, d.StoragePersisted))
            .ToListAsync(cancellationToken);
}
