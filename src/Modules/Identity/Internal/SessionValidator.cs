using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

internal sealed class SessionValidator(SystemWork work, SessionRules rules, TimeProvider time) : ISessionValidator
{
    public Task<bool> IsStillValidAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return work.RunAsync(async (_, tx) =>
        {
            await using var command = tx.CreateCommand("""
                select exists (
                  select 1 from identity.device_session ds
                    join identity.device d on d.id = ds.device_id and d.revoked_at is null
                    join identity.staff s on s.id = ds.staff_id and s.is_active
                   where ds.id = $1 and ds.ended_at is null and ds.expires_at > $2 and ds.last_activity_at >= $3
                     and exists (select 1 from identity.staff_role r where r.staff_id = s.id and r.valid_from <= $2
                                 and (r.valid_to is null or r.valid_to > $2) and (r.site_id is null or r.site_id = d.site_id)))
                """, sessionId, now, now - rules.ServerIdle);
            return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        }, null, cancellationToken);
    }

    public Task<bool> IsDisplayStillValidAsync(Guid deviceId, CancellationToken cancellationToken) => work.RunAsync(async (_, tx) =>
    {
        await using var command = tx.CreateCommand(
            "select exists (select 1 from identity.device where id = $1 and kind in ('display', 'wall_board') and revoked_at is null)", deviceId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }, null, cancellationToken);
}
