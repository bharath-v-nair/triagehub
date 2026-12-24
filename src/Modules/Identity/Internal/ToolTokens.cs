using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>The tool token lives on the session's own row: whatever ends the session ends the token.</summary>
internal sealed class ToolTokens(RequestTransaction transaction, TimeProvider time) : IToolTokens
{
    public async Task<(string Token, DateTimeOffset ExpiresAt)> IssueAsync(Guid sessionId, IReadOnlyList<string> tools, CancellationToken cancellationToken)
    {
        var token = Secrets.NewToken();
        var until = time.GetUtcNow() + IToolTokens.Lifetime;
        await using var save = transaction.CreateCommand("""
            update identity.device_session set tool_token_hash = $2, tool_token_expires_at = $3, tool_names = $4
             where id = $1 and ended_at is null
            """, sessionId, Secrets.Hash(token), until, tools.ToArray());
        return await save.ExecuteNonQueryAsync(cancellationToken) == 1 ? (token, until) : throw new InvalidOperationException("The session has ended.");
    }

    /// <summary>The hashes of the device and the session behind a tool token, and its tools; null when it is unknown or over.</summary>
    public static async Task<(string Device, string Session, string[] Tools)?> FindAsync(RequestTransaction tx, string token, DateTimeOffset now, CancellationToken cancel)
    {
        await using var command = tx.CreateCommand("""
            select d.credential_hash, s.token_hash, s.tool_names from identity.device_session s join identity.device d on d.id = s.device_id
             where s.tool_token_hash = $1 and s.tool_token_expires_at > $2 and s.ended_at is null
            """, Secrets.Hash(token), now);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel) ? (reader.GetString(0), reader.GetString(1), reader.GetFieldValue<string[]>(2)) : null;
    }
}
