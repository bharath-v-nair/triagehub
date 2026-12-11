using System.Diagnostics;
using System.Diagnostics.Metrics;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>
/// One trace per gateway call (ADR 0029), exported by the API's OpenTelemetry set-up (<c>TriageHub.*</c> sources and
/// meters, <c>src/TriageHub.Api/Telemetry.cs</c>). The gateway span carries the OpenTelemetry GenAI attributes
/// (<c>gen_ai.*</c>) plus the prompt id and version, outcome and estimated cost; each model attempt below it is a
/// <c>chat {model}</c> span from Microsoft.Extensions.AI with sensitive data off. Never prompt or answer text.
/// </summary>
internal static class AiTelemetry
{
    public const string SourceName = "TriageHub.Ai";

    public static readonly ActivitySource Source = new(SourceName);

    private static readonly Meter Meter = new(SourceName);

    private static readonly Counter<long> Calls = Meter.CreateCounter<long>("triagehub.ai.calls", "{call}", "AI gateway calls by feature and outcome");

    private static readonly Counter<double> Cost = Meter.CreateCounter<double>("triagehub.ai.cost", "USD", "Estimated model cost at list prices");

    public static Activity? Start(Prompt prompt, AiOptions options, Guid callId)
    {
        var activity = Source.StartActivity($"ai.suggest {prompt.Feature}", ActivityKind.Internal);
        activity?.SetTag("gen_ai.operation.name", "chat")
            .SetTag("gen_ai.provider.name", options.Provider)
            .SetTag("gen_ai.request.model", options.Model)
            .SetTag("triagehub.ai.feature", prompt.Feature)
            .SetTag("triagehub.ai.prompt.id", prompt.Id)
            .SetTag("triagehub.ai.prompt.version", prompt.VersionLabel)
            .SetTag("triagehub.ai.prompt.hash", prompt.Hash)
            .SetTag("triagehub.ai.call_id", callId);
        return activity;
    }

    public static void Finish(Activity? activity, string feature, AiOutcome outcome, int attempts, long inputTokens, long outputTokens, decimal costUsd)
    {
        var outcomeName = AiCallLog.OutcomeName(outcome);
        activity?.SetTag("triagehub.ai.outcome", outcomeName)
            .SetTag("triagehub.ai.attempts", attempts)
            .SetTag("gen_ai.usage.input_tokens", inputTokens)
            .SetTag("gen_ai.usage.output_tokens", outputTokens)
            .SetTag("triagehub.ai.cost_usd", (double)costUsd);
        if (outcome == AiOutcome.Fallback)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "fallback");
        }

        var tags = new TagList { { "triagehub.ai.feature", feature }, { "triagehub.ai.outcome", outcomeName } };
        Calls.Add(1, tags);
        Cost.Add((double)costUsd, new KeyValuePair<string, object?>("triagehub.ai.feature", feature));
    }
}
