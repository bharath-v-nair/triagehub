namespace TriageHub.Modules.Identity.Contracts;

/// <summary>An active staff member and one role they hold at a hospital now.</summary>
public sealed record SiteStaff(Guid StaffId, string DisplayName, string Role, Guid SiteId);

/// <summary>Who works where, for the readiness list of a hospital before it switches (S17, ADR 0043).</summary>
public interface ISiteStaffing
{
    /// <summary>Every active person per hospital role held now, by name, through the request's site scope. Central roles are left out.</summary>
    Task<IReadOnlyList<SiteStaff>> ListAsync(CancellationToken cancellationToken);
}
