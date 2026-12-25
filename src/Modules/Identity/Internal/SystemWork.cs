using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// A short transaction of its own in its own DI scope, as the system role (ADR 0015 S7), for what has to happen before
/// a site scope exists (find the device, the staff member and their roles) or that the app role may not do (change
/// staff, make codes). It commits when the work returns and rolls back if it throws; the request transaction is untouched.
/// </summary>
/// <remarks>A change by an admin of one hospital runs in the scope of that hospital, so the database hides every other one (ADR 0049).</remarks>
internal sealed class SystemWork(IServiceScopeFactory scopes)
{
    public async Task<T> RunAsync<T>(Func<IServiceProvider, RequestTransaction, Task<T>> work, RequestActor? actor, CancellationToken cancellationToken, SiteScope? within = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(cancellationToken, within);
        if (actor is { StaffId: { } staffId })
        {
            scope.ServiceProvider.GetRequiredService<RequestActor>().Set(staffId, actor.Role ?? "", actor.DeviceId);
        }

        var result = await work(scope.ServiceProvider, transaction);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
