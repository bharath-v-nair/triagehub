namespace TriageHub.Modules.Identity.Contracts;

/// <summary>Staff as other modules may check them: ids, and a staff member's own display name for a "With" label only.</summary>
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

    /// <summary>
    /// Display names of these staff members who hold a role at this site, for "With" on the staff wall board (ADR 0019 §3, §10).
    /// A staff label, never a patient's; an id missing from the result is someone the site does not know.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> DisplayNamesAsync(Guid siteId, IReadOnlyCollection<Guid> staffIds, CancellationToken cancellationToken);
}
