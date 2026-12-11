using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

/// <summary>The call log and feature switches in memory, for gateway unit tests (the database versions are integration-tested).</summary>
internal sealed class InMemoryControls : IAiCallLog, IFeatureSwitches
{
    public List<AiCallRecord> Calls { get; } = [];

    public HashSet<(Guid Site, string Feature)> Off { get; } = [];

    public Task<TokensToday> TokensTodayAsync(AiCaller caller, string feature, DateTimeOffset dayStart, CancellationToken cancellationToken)
    {
        var today = Calls.Where(c => c.Caller.SiteId == caller.SiteId && c.Feature == feature && c.StartedAt >= dayStart).ToList();
        return Task.FromResult(new TokensToday(
            today.Where(c => c.Caller.StaffId == caller.StaffId).Sum(c => c.InputTokens + c.OutputTokens),
            today.Sum(c => c.InputTokens + c.OutputTokens)));
    }

    public Task RecordAsync(AiCallRecord call, CancellationToken cancellationToken)
    {
        Calls.Add(call);
        return Task.CompletedTask;
    }

    public Task<bool> IsOnAsync(Guid siteId, string feature, CancellationToken cancellationToken) => Task.FromResult(!Off.Contains((siteId, feature)));
}
