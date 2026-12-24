namespace TriageHub.Modules.Identity.Contracts;

/// <summary>
/// A token that a signed-in person gives to an AI client, so that it can call read tools for them (ADR 0044 §9). It is that
/// person's own session with less: a fixed list of tools, and it ends with the session, the idle limit or its own time.
/// </summary>
public interface IToolTokens
{
    static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>Makes the session's token, in the request transaction. An earlier token of the session stops working. Shown once, stored as a hash.</summary>
    Task<(string Token, DateTimeOffset ExpiresAt)> IssueAsync(Guid sessionId, IReadOnlyList<string> tools, CancellationToken cancellationToken);
}
