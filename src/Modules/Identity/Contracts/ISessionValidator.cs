namespace TriageHub.Modules.Identity.Contracts;

/// <summary>Re-checks an open shift session, for connections that outlive the request that started them (the live hub).</summary>
public interface ISessionValidator
{
    /// <summary>
    /// True while the session is open, its device is not revoked, its user is active with a role valid now, the shift
    /// has not ended and the 15-minute idle limit has not passed. The same rules as every request.
    /// </summary>
    Task<bool> IsStillValidAsync(Guid sessionId, CancellationToken cancellationToken);
}
