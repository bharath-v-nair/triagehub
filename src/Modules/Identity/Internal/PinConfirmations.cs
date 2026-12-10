using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>Takes a session's PIN confirmation in the request transaction: it is used up when the command's own writes commit.</summary>
internal sealed class PinConfirmations(RequestTransaction transaction, TimeProvider time) : IPinConfirmations
{
    public async Task<bool> TakeAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var take = transaction.CreateCommand("""
            update identity.device_session set pin_confirmed_at = null
             where id = $1 and ended_at is null and pin_confirmed_at > $2 and pin_confirmed_at <= $3
            """, sessionId, now - IPinConfirmations.Window, now);
        return await take.ExecuteNonQueryAsync(cancellationToken) == 1;
    }
}
