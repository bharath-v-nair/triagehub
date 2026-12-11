using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>
/// The one path every AI call takes (ADR 0029): mask → model → schema check (one repair) → unmask.
/// The model sees only masked text; the caller gets fields a person confirms, or a fallback, never a guess.
/// </summary>
internal sealed partial class AiGateway(
    [FromKeyedServices(AiGateway.ClientKey)] IChatClient chat,
    PromptCatalog prompts,
    AiOptions options,
    IIdGenerator ids,
    ILogger<AiGateway> log) : IAiGateway
{
    public const string ClientKey = "TriageHub.Ai";

    public async Task<AiResult> SuggestAsync(AiRequest request, CancellationToken cancellationToken)
    {
        var prompt = prompts.Active(request.Feature);
        var callId = ids.NewId();
        if (options.Mode == AiMode.Off)
        {
            return new AiResult(callId, request.Feature, AiOutcome.Off, null, AiResult.OffMessage, prompt.VersionLabel);
        }

        if (request.Input.Length > options.MaxInputChars)
        {
            LogInputTooLong(log, prompt.Id, request.Input.Length);
            return new AiResult(callId, request.Feature, AiOutcome.Fallback, null, AiResult.FallbackMessage, prompt.VersionLabel);
        }

        var masked = PiiMasker.Mask(request.Input, request.Identifiers ?? KnownIdentifiers.None);
        var answer = await StructuredOutput.GetAsync(chat, prompt, masked.Text, options.ChatOptions(prompt), log, cancellationToken);
        if (answer.Fields is null)
        {
            return new AiResult(callId, request.Feature, AiOutcome.Fallback, null, AiResult.FallbackMessage, prompt.VersionLabel);
        }

        return new AiResult(callId, request.Feature, AiOutcome.Suggested, (JsonObject)Unmask(answer.Fields, masked), null, prompt.VersionLabel);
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
