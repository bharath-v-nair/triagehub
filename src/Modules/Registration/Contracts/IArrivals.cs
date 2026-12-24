namespace TriageHub.Modules.Registration.Contracts;

/// <summary>An arrival as other modules see it: no names or other identifying fields (N23).</summary>
public sealed record ArrivalRef(Guid Id, Guid SiteId, string Token, DateOnly TokenDay, DateTimeOffset ArrivedAt, bool BroughtDeadFlag);

/// <summary>An arrival on the board (ADR 0018). Identifying (the name): never log it or put it in an event or an audit row.</summary>
public sealed record ArrivalCard(Guid Id, string Token, string DisplayName, int AgeYears, string Sex, DateTimeOffset ArrivedAt, int Version,
    Guid PatientId, bool IsUnknown);

public sealed record ArrivalIdentifiers(IReadOnlyList<string> Names, IReadOnlyList<string> Phones, string? Uhid, string Token);

/// <summary>
/// Arrivals for the Triage and Board modules (ADR 0015 B8). Every call runs in the request transaction under its site
/// scope, so an arrival of another site is never found.
/// </summary>
public interface IArrivals
{
    Task<ArrivalRef?> FindAsync(Guid arrivalId, CancellationToken cancellationToken);

    /// <summary>The arrival with this token on the IST day of <paramref name="at"/>, at the caller's site (ADR 0015 B4 token-linked stub).</summary>
    Task<ArrivalRef?> FindByTokenAsync(string token, DateTimeOffset at, CancellationToken cancellationToken);

    Task<IReadOnlyList<ArrivalRef>> ListAsync(IReadOnlyCollection<Guid> arrivalIds, CancellationToken cancellationToken);

    /// <summary>A site's arrivals since a time, for the display's "waiting for triage" panel.</summary>
    Task<IReadOnlyList<ArrivalRef>> ListSinceAsync(Guid siteId, DateTimeOffset arrivedFrom, CancellationToken cancellationToken);

    /// <summary>
    /// Every arrival in the caller's scope (all sites for a central role) that came in at or after <paramref name="from"/> and
    /// before <paramref name="to"/>, training excluded: the S8 overview's live day.
    /// </summary>
    Task<IReadOnlyList<ArrivalRef>> ListArrivedBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>The ids of training arrivals in the caller's scope that came in from <paramref name="from"/> to before <paramref name="to"/>.</summary>
    Task<IReadOnlyList<Guid>> ListTrainingIdsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>The other arrivals of this arrival's patient at its site (linked unknown-to-known patients share one patient), any order.</summary>
    Task<IReadOnlyList<ArrivalRef>> ListSamePatientAsync(Guid arrivalId, CancellationToken cancellationToken);

    /// <summary>The board's cards for these arrivals; an unknown patient's name is "Unknown male ~40" (ADR 0017).</summary>
    Task<IReadOnlyList<ArrivalCard>> ListCardsAsync(IReadOnlyCollection<Guid> arrivalIds, CancellationToken cancellationToken);

    /// <summary>The patient's UHID; null while it is pending. Identifying: never log it or put it in an event or an audit row.</summary>
    Task<string?> UhidAsync(Guid arrivalId, CancellationToken cancellationToken);

    /// <summary>
    /// What names these arrivals' people, to take it out of a text that goes to a model or an AI client: the patient, who brought
    /// them and the guardian. An unknown patient has no name here. Identifying: never log it or put it in an event or an audit row.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ArrivalIdentifiers>> IdentifiersAsync(IReadOnlyCollection<Guid> arrivalIds, CancellationToken cancellationToken);

    /// <summary>A user-edited field changed elsewhere (the disposition): bumps <c>arrival.version</c> (ADR 0015 B7).</summary>
    Task BumpVersionAsync(Guid arrivalId, CancellationToken cancellationToken);
}
