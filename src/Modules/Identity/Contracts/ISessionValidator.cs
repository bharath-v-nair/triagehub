namespace TriageHub.Modules.Identity.Contracts;

/// <summary>Re-checks an open shift session, for connections that outlive the request that started them (the live hub).</summary>
public interface ISessionValidator
{
    /// <summary>
    /// True while the session is open, its device is not revoked, its user is active with a role valid now, the shift
    /// has not ended and the 15-minute idle limit has not passed. The same rules as every request.
    /// </summary>
    Task<bool> IsStillValidAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>True while a paired display is still registered as a display and not revoked (it has no session).</summary>
    Task<bool> IsDisplayStillValidAsync(Guid deviceId, CancellationToken cancellationToken);
}

/// <summary>
/// Closes open live connections at once (review S5): the host's hub implements it; Identity calls it when a shift is
/// signed out or a device is revoked, so access ends then rather than at the next re-check.
/// </summary>
public interface ILiveConnectionCloser
{
    void CloseSession(Guid sessionId);

    void CloseDevice(Guid deviceId);
}
