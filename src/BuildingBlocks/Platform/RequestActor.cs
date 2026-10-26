namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Who is acting in this DI scope, for audit rows: set by sign-in for a request (step 1.3a), left empty for background jobs.
/// Holds ids only, never names (N23).
/// </summary>
public sealed class RequestActor
{
    public Guid? StaffId { get; private set; }

    public string? Role { get; private set; }

    public Guid? DeviceId { get; private set; }

    /// <summary>A failed sign-in has a device but no staff member yet.</summary>
    public void SetDevice(Guid deviceId) => DeviceId = deviceId;

    public void Set(Guid staffId, string role, Guid? deviceId)
    {
        StaffId = staffId;
        Role = role;
        DeviceId = deviceId;
    }
}
