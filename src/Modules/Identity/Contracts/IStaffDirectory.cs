namespace TriageHub.Modules.Identity.Contracts;

/// <summary>Staff as other modules may check them: ids only, no names.</summary>
public interface IStaffDirectory
{
    /// <summary>True when the staff member holds any role at this site (under a site scope RLS shows only that site's roles).</summary>
    Task<bool> HoldsRoleAtSiteAsync(Guid staffId, Guid siteId, CancellationToken cancellationToken);

    /// <summary>
    /// True when an active staff member holds the Doctor role at this site and had a shift sign-in here open at one of
    /// <paramref name="times"/> (ADR 0020 §3: a "seen" names a doctor on shift). There is no roster: the shift sign-in is the
    /// only on-shift signal, so a doctor who has not signed in this shift is not on shift.
    /// </summary>
    Task<bool> IsDoctorOnShiftAsync(Guid staffId, Guid siteId, IReadOnlyCollection<DateTimeOffset> times, CancellationToken cancellationToken);
}
