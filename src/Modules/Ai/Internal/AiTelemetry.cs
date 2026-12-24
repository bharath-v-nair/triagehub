using System.Diagnostics;
using System.Diagnostics.Metrics;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>
/// One trace per gateway call (ADR 0029), exported by the API's OpenTelemetry set-up (<c>TriageHub.*</c> sources and
/// meters, <c>src/TriageHub.Api/Telemetry.cs</c>). The gateway span carries the OpenTelemetry GenAI attributes
/// for the request (<c>gen_ai.provider.name</c>, <c>gen_ai.request.model</c>) plus the prompt id and version, outcome,
/// attempts, the call's total tokens and estimated cost; each model attempt below it is a <c>chat {model}</c> span from
/// Microsoft.Extensions.AI carrying that attempt's <c>gen_ai.usage.*</c> (so a backend summing gen_ai tokens counts each
/// once), with sensitive data off. Never prompt or answer text.
/// </summary>
internal static class AiTelemetry
{
    public const string SourceName = "TriageHub.Ai";

    public static readonly ActivitySource Source = new(SourceName);

    private static readonly Meter Meter = new(SourceName);

    private static readonly Counter<long> Calls = Meter.CreateCounter<long>("triagehub.ai.calls", "{call}", "AI gateway calls by feature and outcome");

    private static readonly Counter<long> Embeddings = Meter.CreateCounter<long>("triagehub.ai.embeddings", "{call}", "AI embedding calls by feature and outcome");

    private static readonly Counter<double> Cost = Meter.CreateCounter<double>("triagehub.ai.cost", "USD", "Estimated model cost at list prices");

    public static Activity? Start(Prompt prompt, AiOptions options, Guid callId, string operation = "suggest")
    {
        var activity = Source.StartActivity($"ai.{operation} {prompt.Feature}", ActivityKind.Internal);
        activity?.SetTag("gen_ai.provider.name", options.Provider)
            .SetTag("gen_ai.request.model", options.Model)
            .SetTag("triagehub.ai.feature", prompt.Feature)
            .SetTag("triagehub.ai.prompt.id", prompt.Id)
            .SetTag("triagehub.ai.prompt.version", prompt.VersionLabel)
            .SetTag("triagehub.ai.prompt.hash", prompt.Hash)
            .SetTag("triagehub.ai.call_id", callId);
        return activity;
    }

    /// <summary>One tool call of an agent run: its name and step, and at the end its size or error. Never what it read.</summary>
    public static Activity? StartTool(string feature, string tool, int step) =>
        Source.StartActivity($"execute_tool {tool}", ActivityKind.Internal)
            ?.SetTag("gen_ai.operation.name", "execute_tool")
            .SetTag("gen_ai.tool.name", tool)
            .SetTag("triagehub.ai.feature", feature)
            .SetTag("triagehub.ai.step", step);

    public static Activity? StartEmbedding(string feature, AiOptions options, string model, int inputs) =>
        Source.StartActivity($"ai.embed {feature}", ActivityKind.Internal)
            ?.SetTag("gen_ai.provider.name", options.Provider)
            .SetTag("gen_ai.operation.name", "embeddings")
            .SetTag("gen_ai.request.model", model)
            .SetTag("triagehub.ai.feature", feature)
            .SetTag("triagehub.ai.inputs", inputs);

    public static void FinishEmbedding(Activity? activity, string feature, AiOutcome outcome, long inputTokens, decimal costUsd = 0)
    {
        if (costUsd > 0)
        {
            Cost.Add((double)costUsd, new KeyValuePair<string, object?>("triagehub.ai.feature", feature));
        }

        var outcomeName = AiCallLog.OutcomeName(outcome);
        activity?.SetTag("triagehub.ai.outcome", outcomeName).SetTag("gen_ai.usage.input_tokens", inputTokens);
        if (outcome == AiOutcome.Fallback)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "fallback");
        }

        Embeddings.Add(1, new TagList { { "triagehub.ai.feature", feature }, { "triagehub.ai.outcome", outcomeName } });
    }

    public static void Finish(Activity? activity, string feature, AiOutcome outcome, int attempts, long inputTokens, long outputTokens, decimal costUsd)
    {
        var outcomeName = AiCallLog.OutcomeName(outcome);
        activity?.SetTag("triagehub.ai.outcome", outcomeName)
            .SetTag("triagehub.ai.attempts", attempts)
            .SetTag("triagehub.ai.usage.input_tokens", inputTokens)
            .SetTag("triagehub.ai.usage.output_tokens", outputTokens)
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
