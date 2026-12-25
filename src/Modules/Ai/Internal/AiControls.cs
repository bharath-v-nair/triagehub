using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>One finished call, as written to <c>ai.call</c>.</summary>
internal sealed record AiCallRecord(
    Guid CallId, AiCaller Caller, string Feature, string PromptVersion, string Model, AiOutcome Outcome,
    int Attempts, long InputTokens, long OutputTokens, decimal EstimatedCostUsd, DateTimeOffset StartedAt, int DurationMs,
    IReadOnlyList<string> Fields);

/// <summary>Tokens a person and a feature have used today at the caller's site.</summary>
internal sealed record TokensToday(long ByUser, long ByFeature);

/// <summary>The call log the budget is counted from; one source of truth, no separate counter to drift.</summary>
internal interface IAiCallLog
{
    Task<TokensToday> TokensTodayAsync(AiCaller caller, string feature, DateTimeOffset dayStart, CancellationToken cancellationToken);

    Task RecordAsync(AiCallRecord call, CancellationToken cancellationToken);
}

/// <summary>The per-site feature switch, read on every call so a change works at once, with no restart and no cache.</summary>
internal interface IFeatureSwitches
{
    Task<bool> IsOnAsync(Guid siteId, string feature, CancellationToken cancellationToken);
}

/// <summary>
/// The call log, the budget and the switches, each read or written in a short transaction of its own (its own DI scope,
/// scoped to the caller's site), never in the feature's request transaction: the call row survives a feature that fails
/// afterwards, no connection is held open across the model's round trip, and a cancelled call is still counted.
/// </summary>
internal sealed class AiStore(IServiceScopeFactory scopes, RequestActor actor)
{
    public async Task<T> RunAsync<T>(Guid siteId, Func<AiDbContext, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(cancellationToken);
        await transaction.ApplyScopeAsync(SiteScope.Site(siteId), cancellationToken);
        if (actor.StaffId is { } staffId)
        {
            scope.ServiceProvider.GetRequiredService<RequestActor>().Set(staffId, actor.Role ?? "", actor.DeviceId);
        }

        var result = await work(scope.ServiceProvider.GetRequiredService<AiDbContext>());
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}

internal sealed class AiCalls(AiStore store) : IAiCalls
{
    public Task<bool> AnsweredAsync(Guid callId, string feature, AiCaller caller, CancellationToken cancellationToken) =>
        store.RunAsync(caller.SiteId, db => db.Calls.AsNoTracking().AnyAsync(
            c => c.Id == callId && c.Feature == feature && c.SiteId == caller.SiteId && c.StaffId == caller.StaffId && c.Outcome == "suggested", cancellationToken), cancellationToken);
}

internal sealed class AiCallLog(AiStore store) : IAiCallLog
{
    public Task<TokensToday> TokensTodayAsync(AiCaller caller, string feature, DateTimeOffset dayStart, CancellationToken cancellationToken) =>
        store.RunAsync(caller.SiteId, async db =>
        {
            var today = db.Calls.AsNoTracking().Where(c => c.SiteId == caller.SiteId && c.Feature == feature && c.StartedAt >= dayStart);
            var byFeature = await today.SumAsync(c => c.InputTokens + c.OutputTokens, cancellationToken);
            var byUser = await today.Where(c => c.StaffId == caller.StaffId).SumAsync(c => c.InputTokens + c.OutputTokens, cancellationToken);
            return new TokensToday(byUser, byFeature);
        }, cancellationToken);

    public Task RecordAsync(AiCallRecord call, CancellationToken cancellationToken) =>
        store.RunAsync(call.Caller.SiteId, async db =>
        {
            db.Calls.Add(new AiCall
            {
                Id = call.CallId,
                SiteId = call.Caller.SiteId,
                StaffId = call.Caller.StaffId,
                Feature = call.Feature,
                PromptVersion = call.PromptVersion,
                Model = call.Model,
                Outcome = OutcomeName(call.Outcome),
                Attempts = call.Attempts,
                InputTokens = call.InputTokens,
                OutputTokens = call.OutputTokens,
                EstimatedCostUsd = call.EstimatedCostUsd,
                StartedAt = call.StartedAt,
                DurationMs = call.DurationMs,
                Fields = [.. call.Fields],
            });
            return await db.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

    public static string OutcomeName(AiOutcome outcome) => outcome switch
    {
        AiOutcome.Suggested => "suggested",
        AiOutcome.Fallback => "fallback",
        AiOutcome.Off => "off",
        AiOutcome.OverBudget => "over_budget",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };
}

internal sealed class FeatureSwitches(AiStore store, AiOptions options) : IFeatureSwitches
{
    public Task<bool> IsOnAsync(Guid siteId, string feature, CancellationToken cancellationToken) =>
        store.RunAsync(siteId, async db =>
            await db.Switches.AsNoTracking().Where(s => s.SiteId == siteId && s.Feature == feature).Select(s => (bool?)s.Enabled)
                .FirstOrDefaultAsync(cancellationToken) ?? options.FeaturesOnByDefault, cancellationToken);
}

internal static class IstDay
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    public static DateTimeOffset StartOf(DateTimeOffset now)
    {
        var local = now.ToOffset(Ist);
        return new DateTimeOffset(local.Date, Ist).ToUniversalTime();
    }
}
