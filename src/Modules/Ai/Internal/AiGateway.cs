using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>
/// The one path every AI call takes (ADR 0029): feature switch → budget → mask → model → schema check (one repair) →
/// unmask → call log. The model sees only masked text; the caller gets fields a person confirms, or a fallback, never a guess.
/// </summary>
internal sealed partial class AiGateway(
    [FromKeyedServices(AiGateway.ClientKey)] IChatClient chat,
    PromptCatalog prompts,
    AiOptions options,
    IFeatureSwitches switches,
    IAiCallLog calls,
    IIdGenerator ids,
    TimeProvider time,
    ILogger<AiGateway> log) : IAiGateway
{
    public const string ClientKey = "TriageHub.Ai";

    public async Task<AiResult> SuggestAsync(AiRequest request, CancellationToken cancellationToken)
    {
        var prompt = prompts.Active(request.Feature);
        var callId = ids.NewId();
        var startedAt = time.GetUtcNow();
        var clock = Stopwatch.StartNew();
        using var activity = AiTelemetry.Start(prompt, options, callId);

        if (options.Mode == AiMode.Off || !await switches.IsOnAsync(request.Caller.SiteId, request.Feature, cancellationToken))
        {
            return await FinishAsync(Outcome(AiOutcome.Off, AiResult.OffMessage), null);
        }

        var used = await calls.TokensTodayAsync(request.Caller, request.Feature, IstDay.StartOf(startedAt), cancellationToken);
        if (used.ByUser >= options.UserTokensPerDay || used.ByFeature >= options.FeatureTokensPerDay)
        {
            return await FinishAsync(Outcome(AiOutcome.OverBudget, AiResult.OverBudgetMessage), null);
        }

        if (request.Input.Length > options.MaxInputChars)
        {
            LogInputTooLong(log, prompt.Id, request.Input.Length);
            return await FinishAsync(Outcome(AiOutcome.Fallback, AiResult.FallbackMessage), null);
        }

        var masked = PiiMasker.Mask(request.Input, request.Identifiers ?? KnownIdentifiers.None);
        StructuredAnswer answer;
        try
        {
            answer = await StructuredOutput.GetAsync(chat, prompt, masked.Text, options.ChatOptions(prompt), log, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller left mid-call: the model may have been reached, so the call is still logged (tokens unknown).
            await FinishAsync(Outcome(AiOutcome.Fallback, AiResult.FallbackMessage), null);
            throw;
        }

        var result = answer.Fields is null
            ? Outcome(AiOutcome.Fallback, AiResult.FallbackMessage)
            : Outcome(AiOutcome.Suggested, null) with { Fields = (JsonObject)Unmask(answer.Fields, masked) };
        return await FinishAsync(result, answer);

        AiResult Outcome(AiOutcome outcome, string? message) => new(callId, request.Feature, outcome, null, message, prompt.VersionLabel);

        // Every outcome is logged, so the ledger and the budget count the same calls. Never the content.
        async Task<AiResult> FinishAsync(AiResult result, StructuredAnswer? answer)
        {
            var (input, output) = (answer?.InputTokens ?? 0, answer?.OutputTokens ?? 0);
            IReadOnlyList<string> fields = result.Fields is { } suggested ? [.. suggested.Select(f => f.Key)] : [];
            var cost = options.EstimateCostUsd(input, output);
            AiTelemetry.Finish(activity, request.Feature, result.Outcome, answer?.Attempts ?? 0, input, output, cost);
            await calls.RecordAsync(
                new AiCallRecord(
                    callId, request.Caller, request.Feature, prompt.VersionLabel, options.Model, result.Outcome, answer?.Attempts ?? 0,
                    input, output, cost, startedAt, (int)clock.ElapsedMilliseconds, fields),
                CancellationToken.None); // a short insert; it must land even when the caller has gone
            return result;
        }
    }

    /// <summary>Puts this call's identifiers back into every string in the answer.</summary>
    private static JsonNode Unmask(JsonNode node, MaskedText masked) => node switch
    {
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, p.Value is null ? null : (JsonNode?)Unmask(p.Value, masked)))),
        JsonArray array => new JsonArray([.. array.Select(item => item is null ? null : Unmask(item, masked))]),
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(masked.Unmask(text)),
        _ => node.DeepClone(),
    };

    [LoggerMessage(EventId = 7103, Level = LogLevel.Warning, Message = "AI input too long: prompt {PromptId}, {Length} characters")]
    private static partial void LogInputTooLong(ILogger log, string promptId, int length);
}
