namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Who is signed in on which device for this request, set by the session middleware (step 1.3a) after it checked that the
/// device, the user, their role and the shift are all still valid. Empty for anonymous and device-only endpoints.
/// Ids and roles only, never names or secrets in logs (N23).
/// </summary>
public sealed class RequestSession
{
    public bool IsSignedIn => StaffId is not null;

    public Guid? SessionId { get; private set; }

    public Guid? StaffId { get; private set; }

    public string DisplayName { get; private set; } = "";

    public IReadOnlyList<string> Roles { get; private set; } = [];

    public Guid? DeviceId { get; private set; }

    public string? DeviceKind { get; private set; }

    /// <summary>The device's site; central roles read all sites but still sign in on a device at one.</summary>
    public Guid? SiteId { get; private set; }

    public DateTimeOffset ShiftExpiresAt { get; private set; }

    public bool IsCentral { get; private set; }

    public void Set(Guid sessionId, Guid staffId, string displayName, IReadOnlyList<string> roles, bool isCentral,
        Guid deviceId, string deviceKind, Guid siteId, DateTimeOffset shiftExpiresAt)
    {
        SessionId = sessionId;
        StaffId = staffId;
        DisplayName = displayName;
        Roles = roles;
        IsCentral = isCentral;
        DeviceId = deviceId;
        DeviceKind = deviceKind;
        SiteId = siteId;
        ShiftExpiresAt = shiftExpiresAt;
    }

    public bool InRole(string role) => Roles.Contains(role);
}
