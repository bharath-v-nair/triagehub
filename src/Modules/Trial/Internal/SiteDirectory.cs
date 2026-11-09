using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Trial.Internal;

internal sealed class SiteDirectory(TrialDbContext db) : ISiteDirectory
{
    public async Task<IReadOnlyList<SiteRef>> ListAsync(CancellationToken cancellationToken) =>
        await db.Sites.AsNoTracking().OrderBy(s => s.Code).Select(s => new SiteRef(s.Id, s.Code, s.Name)).ToListAsync(cancellationToken);
}
