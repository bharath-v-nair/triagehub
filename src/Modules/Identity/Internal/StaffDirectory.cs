using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

internal sealed class StaffDirectory(IdentityDbContext db) : IStaffDirectory
{
    private static readonly string[] Clinical = ["Nurse", "Doctor"];

    public Task<bool> HoldsRoleAtSiteAsync(Guid staffId, Guid siteId, CancellationToken cancellationToken) =>
        db.StaffRoles.AsNoTracking().AnyAsync(r => r.StaffId == staffId && r.SiteId == siteId, cancellationToken);

    public async Task<bool> IsDoctorOnShiftAsync(Guid staffId, Guid siteId, IReadOnlyCollection<DateTimeOffset> times, CancellationToken cancellationToken)
    {
        foreach (var at in times)
        {
            if (await OnShift(db, siteId, at).AnyAsync(id => id == staffId, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<IReadOnlyDictionary<Guid, string>> DisplayNamesAsync(Guid siteId, IReadOnlyCollection<Guid> staffIds, CancellationToken cancellationToken) =>
        staffIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Staff.AsNoTracking()
                .Where(s => staffIds.Contains(s.Id) && db.StaffRoles.Any(r => r.StaffId == s.Id && r.SiteId == siteId))
                .ToDictionaryAsync(s => s.Id, s => s.DisplayName, cancellationToken);

    /// <summary>The pick list for "doctor seen" (ADR 0020 §3, hazard H27): the site's doctors on shift now, by name.</summary>
    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/staff/doctors-on-shift", async (RequestSession session, IdentityDbContext db, TimeProvider time, CancellationToken cancel) =>
    {
        if (session is not { SiteId: { } site, IsCentral: false } || !Clinical.Any(session.InRole))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Nurses and doctors only");
        }

        var onShift = OnShift(db, site, time.GetUtcNow());
        var items = await db.Staff.AsNoTracking().Where(s => onShift.Contains(s.Id)).OrderBy(s => s.DisplayName)
            .Select(s => new { staffId = s.Id, displayName = s.DisplayName }).ToListAsync(cancel);
        return TypedResults.Ok(new { items });
    });

    /// <summary>Active staff with the Doctor role valid at the site at <paramref name="at"/> and a shift sign-in there open then (not ended, not expired).</summary>
    private static IQueryable<Guid> OnShift(IdentityDbContext db, Guid siteId, DateTimeOffset at) =>
        db.DeviceSessions.AsNoTracking()
            .Where(s => s.SiteId == siteId && s.ShiftStartedAt <= at && s.ExpiresAt > at && (s.EndedAt == null || s.EndedAt > at))
            .Select(s => s.StaffId)
            .Where(id => db.StaffRoles.Any(r => r.StaffId == id && r.SiteId == siteId && r.Role == "Doctor" && r.ValidFrom <= at && (r.ValidTo == null || r.ValidTo > at))
                         && db.Staff.Any(s => s.Id == id && s.IsActive));
}
