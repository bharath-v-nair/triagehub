namespace TriageHub.Modules.Identity.Contracts;

/// <summary>A registered device as the ops view sees it (S7): what it is, when it was last seen, what it last reported.</summary>
/// <param name="Backlog">Unsent commands at its last report; null when it never reported.</param>
/// <param name="OldestUnsentAt">Server time the oldest of them was saved; null when none.</param>
public sealed record DeviceStatus(
    Guid Id, Guid SiteId, string Kind, string Label, DateTimeOffset? LastSeenAt, int? Backlog, DateTimeOffset? OldestUnsentAt, bool? StoragePersisted);

public interface IDeviceStatusReader
{
    /// <summary>Every device not revoked, through the request's site scope (a site role sees only its own site).</summary>
    Task<IReadOnlyList<DeviceStatus>> ListAsync(CancellationToken cancellationToken);
}
