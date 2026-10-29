using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Registration.Internal;

internal sealed class ArrivalDirectory(RegistrationDbContext db) : IArrivals
{
    private static readonly System.Linq.Expressions.Expression<Func<Arrival, ArrivalRef>> Ref =
        a => new ArrivalRef(a.Id, a.SiteId, a.Token, a.TokenDay, a.ArrivedAt, a.BroughtDeadFlag);

    public Task<ArrivalRef?> FindAsync(Guid arrivalId, CancellationToken cancellationToken) =>
        db.Arrivals.AsNoTracking().Where(a => a.Id == arrivalId).Select(Ref).FirstOrDefaultAsync(cancellationToken);

    public Task<ArrivalRef?> FindByTokenAsync(string token, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var day = Identity.IstDay(at);
        return db.Arrivals.AsNoTracking().Where(a => a.TokenDay == day && a.Token == token).Select(Ref).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ArrivalRef>> ListAsync(IReadOnlyCollection<Guid> arrivalIds, CancellationToken cancellationToken) =>
        await db.Arrivals.AsNoTracking().Where(a => arrivalIds.Contains(a.Id)).Select(Ref).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ArrivalRef>> ListSinceAsync(Guid siteId, DateTimeOffset arrivedFrom, CancellationToken cancellationToken) =>
        await db.Arrivals.AsNoTracking().Where(a => a.SiteId == siteId && a.ArrivedAt >= arrivedFrom).OrderBy(a => a.ArrivedAt).Select(Ref).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ArrivalRef>> ListSamePatientAsync(Guid arrivalId, CancellationToken cancellationToken) =>
        await db.Arrivals.AsNoTracking()
            .Where(a => a.Id != arrivalId && db.Arrivals.Any(current => current.Id == arrivalId && current.PatientId == a.PatientId && current.SiteId == a.SiteId))
            .Select(Ref).ToListAsync(cancellationToken);

    public Task<string?> UhidAsync(Guid arrivalId, CancellationToken cancellationToken) =>
        db.Arrivals.AsNoTracking().Where(a => a.Id == arrivalId).Join(db.Patients, a => a.PatientId, p => p.Id, (_, p) => p.Uhid).FirstOrDefaultAsync(cancellationToken);

    public async Task BumpVersionAsync(Guid arrivalId, CancellationToken cancellationToken)
    {
        var arrival = await db.Arrivals.FirstAsync(a => a.Id == arrivalId, cancellationToken);
        arrival.Version++;
        await db.SaveChangesAsync(cancellationToken);
    }
}
