using System.Text.Json.Nodes;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <param name="Zone">The most urgent result of the evaluations; null when none could run.</param>
/// <param name="RuleVersionId">The version the zone came from (the version in effect when both agree).</param>
/// <param name="RetriageMinutes">Per zone, the shorter interval of the versions that ran; 15 minutes for every zone when none ran.</param>
internal sealed record ServerVerdict(string? Zone, Guid? RuleVersionId, IReadOnlyDictionary<string, int> RetriageMinutes, string ResultJson);

/// <summary>
/// The server's re-evaluation (ADR 0007; review S11). It runs the device's version and the version in effect at the site
/// at the clinical time, and keeps the more urgent result, so a stale, unknown or failing version never makes the result
/// less urgent. The verdict is stored and alerted on; it never changes the nurse's confirmed zone.
/// </summary>
internal static class ServerEvaluation
{
    private static readonly string[] Urgency = ["green", "incomplete", "yellow", "red"];

    private static readonly Dictionary<string, int> FailSafeMinutes = new() { ["red"] = 15, ["yellow"] = 15, ["green"] = 15 };

    /// <summary>Higher is more urgent; "incomplete" ranks above green (the server cannot call it green). Unknown or null is −1.</summary>
    public static int Rank(string? zone) => Array.IndexOf(Urgency, zone);

    public static async Task<ServerVerdict> EvaluateAsync(
        IRuleVersions versions, IRuleEvaluator evaluator, Guid siteId, Guid deviceVersionId, DateTimeOffset clinicalAt, string inputsJson,
        List<string> flags, CancellationToken cancellationToken)
    {
        var device = await versions.FindAsync(deviceVersionId, cancellationToken);
        var inEffect = await versions.InEffectAsync(siteId, clinicalAt, cancellationToken);
        if (device is null)
        {
            flags.Add("unknown_rule_version");
        }

        if (inEffect is null)
        {
            flags.Add("no_rule_version_in_effect");
        }
        else if (device is not null && device.Id != inEffect.Id)
        {
            flags.Add("stale_rule_version");
        }

        string? zone = null;
        Guid? zoneVersion = null;
        var minutes = new Dictionary<string, int>();
        var results = new JsonObject();
        foreach (var version in new[] { inEffect, device }.OfType<RuleVersionInfo>().DistinctBy(v => v.Id))
        {
            foreach (var (name, interval) in version.RetriageMinutes)
            {
                minutes[name] = Math.Min(interval, minutes.GetValueOrDefault(name, int.MaxValue));
            }

            try
            {
                var result = evaluator.Evaluate(version.Definition, inputsJson);
                results[version.Id.ToString()] = JsonNode.Parse(result.Json);
                (zone, zoneVersion) = Rank(result.Suggestion) > Rank(zone) ? (result.Suggestion, version.Id) : (zone, zoneVersion);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A clinical command is never rejected for its content (ADR 0015 B6): store it, flag it, alert.
                results[version.Id.ToString()] = new JsonObject { ["error"] = e.GetType().Name };
                if (!flags.Contains("server_evaluation_failed"))
                {
                    flags.Add("server_evaluation_failed");
                }
            }
        }

        return new ServerVerdict(zone, zoneVersion ?? inEffect?.Id ?? device?.Id, minutes.Count > 0 ? minutes : FailSafeMinutes, results.ToJsonString());
    }
}
