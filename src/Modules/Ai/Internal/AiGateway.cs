using System.Collections.Concurrent;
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
    [FromKeyedServices(AiGateway.ClientKey)] IEmbeddingGenerator<string, Embedding<float>> embedder,
    PromptCatalog prompts,
    AiOptions options,
    IFeatureSwitches switches,
    IAiCallLog calls,
    IIdGenerator ids,
    TimeProvider time,
    ILogger<AiGateway> log) : IAiGateway
{
    public const string ClientKey = "TriageHub.Ai";

    private static readonly ConcurrentDictionary<Guid, bool> Running = new(); // this class lives for one request, the runs of a person do not

    public async Task<AiResult> SuggestAsync(AiRequest request, CancellationToken cancellationToken)
    {
        if ((request.Photo is not null) != (request.Feature == AiFeatures.PaperPhoto))
        {
            throw new ArgumentException("Only the paper photo reader sends a photo, and it always does (ADR 0051).", nameof(request));
        }

        using var call = Begin(request.Feature, request.Caller, "suggest");
        if (await StoppedAsync(call, request.Input, cancellationToken) is { } stopped)
        {
            return await FinishAsync(call, stopped, null);
        }

        var masked = PiiMasker.Mask(request.Input, request.Identifiers ?? KnownIdentifiers.None);
        StructuredAnswer answer;
        try
        {
            answer = await StructuredOutput.GetAsync(
                chat, call.Prompt, masked.Text, options.ChatOptions(call.Prompt), log, cancellationToken, request.Sources, request.Check, request.InputLabel, request.RepairHint, request.Photo);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller left mid-call: the model may have been reached, so the call is still logged (tokens unknown).
            await FinishAsync(call, call.Outcome(AiOutcome.Fallback, AiResult.FallbackMessage), null);
            throw;
        }

        var result = answer.Fields is null
            ? call.Outcome(AiOutcome.Fallback, AiResult.FallbackMessage) with
            {
                Failure = answer.FailureReason == "provider" ? AiFailure.Provider : AiFailure.Invalid,
            }
            : call.Outcome(AiOutcome.Suggested, null) with { Fields = (JsonObject)Unmask(answer.Fields, masked) };
        return await FinishAsync(call, result, answer);
    }

    public async Task<AiAgentResult> RunAgentAsync(AiAgentRequest request, CancellationToken cancellationToken)
    {
        using var call = Begin(request.Feature, request.Caller, "agent");
        if (await StoppedAsync(call, request.Input, cancellationToken) is { } stopped)
        {
            return new AiAgentResult(await FinishAsync(call, stopped, null), [], 0);
        }

        // One run at a time for a person: the budget is counted when a run ends, so many at once would pass it unseen.
        if (!Running.TryAdd(request.Caller.StaffId, true))
        {
            return new AiAgentResult(await FinishAsync(call, call.Outcome(AiOutcome.Fallback, AiResult.FallbackMessage) with { Failure = AiFailure.LimitReached }, null), [], 0);
        }

        try
        {
            return await RunLoopAsync(call, request, cancellationToken);
        }
        finally
        {
            Running.TryRemove(request.Caller.StaffId, out _);
        }
    }

    private async Task<AiAgentResult> RunLoopAsync(Call call, AiAgentRequest request, CancellationToken cancellationToken)
    {
        var loop = new AgentLoop(chat, call.Prompt, options, request, log);
        try
        {
            await loop.RunAsync(cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            await FinishAsync(call, call.Outcome(AiOutcome.Fallback, AiResult.FallbackMessage), loop.Spent(null));
            throw;
        }

        var result = loop.Fields is null
            ? call.Outcome(AiOutcome.Fallback, AiResult.FallbackMessage) with { Failure = loop.Failure }
            : call.Outcome(AiOutcome.Suggested, null) with { Fields = loop.Fields };
        return new AiAgentResult(await FinishAsync(call, result, loop.Spent(loop.Fields)), loop.ToolsRead, loop.Steps);
    }

    private Call Begin(string feature, AiCaller caller, string operation)
    {
        var prompt = prompts.Active(feature);
        var callId = ids.NewId();
        return new Call(callId, feature, caller, prompt, time.GetUtcNow(), Stopwatch.StartNew(), AiTelemetry.Start(prompt, options, callId, operation));
    }

    /// <summary>The checks before any model call, in this order: switch, budget, length. Null: go on.</summary>
    private async Task<AiResult?> StoppedAsync(Call call, string input, CancellationToken cancellationToken)
    {
        if (options.Mode == AiMode.Off || (call.Feature == AiFeatures.PaperPhoto && !options.PaperPhotos) || !await switches.IsOnAsync(call.Caller.SiteId, call.Feature, cancellationToken))
        {
            return call.Outcome(AiOutcome.Off, AiResult.OffMessage);
        }

        var used = await calls.TokensTodayAsync(call.Caller, call.Feature, IstDay.StartOf(call.StartedAt), cancellationToken);
        var limit = options.TokensPerDay(call.Feature);
        if (used.ByUser >= limit.User || used.ByFeature >= limit.Feature)
        {
            return call.Outcome(AiOutcome.OverBudget, AiResult.OverBudgetMessage);
        }

        if (input.Length > options.MaxInputChars)
        {
            LogInputTooLong(log, call.Prompt.Id, input.Length);
            return call.Outcome(AiOutcome.Fallback, AiResult.FallbackMessage) with { Failure = AiFailure.InputTooLong };
        }

        return null;
    }

    // Every outcome is logged, so the ledger and the budget count the same calls. Never the content.
    private async Task<AiResult> FinishAsync(Call call, AiResult result, StructuredAnswer? answer)
    {
        var (input, output) = (answer?.InputTokens ?? 0, answer?.OutputTokens ?? 0);
        IReadOnlyList<string> fields = result.Fields is { } suggested ? [.. suggested.Select(f => f.Key)] : [];
        var cost = options.EstimateCostUsd(input, output);
        AiTelemetry.Finish(call.Activity, call.Feature, result.Outcome, answer?.Attempts ?? 0, input, output, cost);
        await calls.RecordAsync(
            new AiCallRecord(
                call.Id, call.Caller, call.Feature, call.Prompt.VersionLabel, options.Model, result.Outcome, answer?.Attempts ?? 0,
                input, output, cost, call.StartedAt, (int)call.Clock.ElapsedMilliseconds, fields),
            CancellationToken.None); // a short insert; it must land even when the caller has gone
        return result with { InputTokens = input, OutputTokens = output };
    }

    /// <summary>One call to the gateway, from its first check to its row in the call log.</summary>
    private sealed record Call(Guid Id, string Feature, AiCaller Caller, Prompt Prompt, DateTimeOffset StartedAt, Stopwatch Clock, Activity? Activity) : IDisposable
    {
        public AiResult Outcome(AiOutcome outcome, string? message) => new(Id, Feature, outcome, null, message, Prompt.VersionLabel);

        public void Dispose() => Activity?.Dispose();
    }

    public async Task<AiEmbeddings> EmbedAsync(AiEmbeddingRequest request, CancellationToken cancellationToken)
    {
        var model = options.EmbeddingModelFor();
        if (options.Mode == AiMode.Off || !await switches.IsOnAsync(request.Caller.SiteId, request.Feature, cancellationToken))
        {
            return new AiEmbeddings(AiOutcome.Off, null, model);
        }

        if (request.Inputs.Count == 0)
        {
            return new AiEmbeddings(AiOutcome.Suggested, [], model);
        }

        // Typed text is length-checked like a chat input. Its tokens are not budgeted: a question's embedding is a few
        // tokens and the answer call that follows it is checked against the budget (ADR 0031).
        if (!request.ServerText && request.Inputs.Any(i => i.Length > options.MaxInputChars))
        {
            LogInputTooLong(log, request.Feature, request.Inputs.Max(i => i.Length));
            return new AiEmbeddings(AiOutcome.Fallback, null, model);
        }

        // A question can name a patient; the server's own documents are sent as they are.
        IReadOnlyList<string> inputs = request.ServerText
            ? request.Inputs
            : [.. request.Inputs.Select(i => PiiMasker.Mask(i, KnownIdentifiers.None).Text)];
        using var activity = AiTelemetry.StartEmbedding(request.Feature, options, model, inputs.Count);
        try
        {
            var vectors = await embedder.GenerateAsync(inputs, new EmbeddingGenerationOptions { Dimensions = AiOptions.EmbeddingDimensions }, cancellationToken);
            if (vectors.Count != inputs.Count || vectors.Any(v => v.Vector.Length != AiOptions.EmbeddingDimensions))
            {
                LogEmbeddingShape(log, request.Feature, vectors.Count, inputs.Count);
                AiTelemetry.FinishEmbedding(activity, request.Feature, AiOutcome.Fallback, 0);
                return new AiEmbeddings(AiOutcome.Fallback, null, model);
            }

            var tokens = vectors.Usage?.InputTokenCount ?? 0;
            AiTelemetry.FinishEmbedding(activity, request.Feature, AiOutcome.Suggested, tokens, options.EstimateEmbeddingCostUsd(tokens));
            return new AiEmbeddings(AiOutcome.Suggested, [.. vectors.Select(v => v.Vector.ToArray())], model);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AiTelemetry.FinishEmbedding(activity, request.Feature, AiOutcome.Fallback, 0); // the caller left; the span still ends
            throw;
        }
        catch (Exception ex)
        {
            LogEmbeddingFailed(log, request.Feature, ex.GetType().Name);
            AiTelemetry.FinishEmbedding(activity, request.Feature, AiOutcome.Fallback, 0);
            return new AiEmbeddings(AiOutcome.Fallback, null, model);
        }
    }

    /// <summary>Puts this call's identifiers back into every string in the answer.</summary>
    internal static JsonNode Unmask(JsonNode node, MaskedText masked) => node switch
    {
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, p.Value is null ? null : (JsonNode?)Unmask(p.Value, masked)))),
        JsonArray array => new JsonArray([.. array.Select(item => item is null ? null : Unmask(item, masked))]),
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(masked.Unmask(text)),
        _ => node.DeepClone(),
    };

    [LoggerMessage(EventId = 7105, Level = LogLevel.Warning, Message = "AI embedding failed: feature {Feature}, {ErrorType}")]
    private static partial void LogEmbeddingFailed(ILogger log, string feature, string errorType);

    [LoggerMessage(EventId = 7106, Level = LogLevel.Warning, Message = "AI embedding had the wrong shape: feature {Feature}, {Got} vectors for {Expected} inputs")]
    private static partial void LogEmbeddingShape(ILogger log, string feature, int got, int expected);

    [LoggerMessage(EventId = 7103, Level = LogLevel.Warning, Message = "AI input too long: prompt {PromptId}, {Length} characters")]
    private static partial void LogInputTooLong(ILogger log, string promptId, int length);
}
