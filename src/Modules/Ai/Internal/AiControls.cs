using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>One finished call, as written to <c>ai.call</c>.</summary>
internal sealed record AiCallRecord(
    Guid CallId, AiCaller Caller, string Feature, string PromptVersion, string Model, AiOutcome Outcome,
    int Attempts, long InputTokens, long OutputTokens, decimal EstimatedCostUsd, DateTimeOffset StartedAt, int DurationMs);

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

internal sealed class AiCallLog(AiDbContext db) : IAiCallLog
{
    public async Task<TokensToday> TokensTodayAsync(AiCaller caller, string feature, DateTimeOffset dayStart, CancellationToken cancellationToken)
    {
        var today = db.Calls.AsNoTracking().Where(c => c.SiteId == caller.SiteId && c.Feature == feature && c.StartedAt >= dayStart);
        var byFeature = await today.SumAsync(c => c.InputTokens + c.OutputTokens, cancellationToken);
        var byUser = await today.Where(c => c.StaffId == caller.StaffId).SumAsync(c => c.InputTokens + c.OutputTokens, cancellationToken);
        return new TokensToday(byUser, byFeature);
    }

    public async Task RecordAsync(AiCallRecord call, CancellationToken cancellationToken)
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
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public static string OutcomeName(AiOutcome outcome) => outcome switch
    {
        AiOutcome.Suggested => "suggested",
        AiOutcome.Fallback => "fallback",
        AiOutcome.Off => "off",
        AiOutcome.OverBudget => "over_budget",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };
}

internal sealed class FeatureSwitches(AiDbContext db, AiOptions options) : IFeatureSwitches
{
    public async Task<bool> IsOnAsync(Guid siteId, string feature, CancellationToken cancellationToken) =>
        await db.Switches.AsNoTracking().Where(s => s.SiteId == siteId && s.Feature == feature).Select(s => (bool?)s.Enabled)
            .FirstOrDefaultAsync(cancellationToken) ?? options.FeaturesOnByDefault;
}

/// <summary>The IST day the budget resets on (the sites are all in Kerala).</summary>
internal static class IstDay
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    public static DateTimeOffset StartOf(DateTimeOffset now)
    {
        var local = now.ToOffset(Ist);
        return new DateTimeOffset(local.Date, Ist).ToUniversalTime();
    }
}
