using System.Text.Json.Nodes;

namespace TriageHub.Modules.Ai.Contracts;

/// <summary>
/// The one door to every AI call (ADR 0029). It checks the feature is on and within budget, masks identifiers, calls the
/// model, checks the answer against the feature's fixed schema, and returns either fields a person must confirm or a
/// clean fallback. It never returns a guess, and no feature's schema holds a zone or a priority (ADR 0013).
/// </summary>
public interface IAiGateway
{
    Task<AiResult> SuggestAsync(AiRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// One agent run (ADR 0044): the model asks for the read-only tools it needs, step by step, then answers. The same
    /// switch, budget, masking, schema check and call log as <see cref="SuggestAsync"/>, plus limits on steps, tokens and
    /// time. A run that reaches a limit gives no lines.
    /// </summary>
    Task<AiAgentResult> RunAgentAsync(AiAgentRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Embeds texts for retrieval (ADR 0031): the same switch, masking, resilience and tracing as a chat call. Embedding
    /// calls are not written to the call log, which keeps one row per answer.
    /// </summary>
    Task<AiEmbeddings> EmbedAsync(AiEmbeddingRequest request, CancellationToken cancellationToken);
}

/// <summary>For a module that stores which AI call its record began with.</summary>
public interface IAiCalls
{
    /// <summary>Whether this person, at this hospital, got an answer of this feature in this call.</summary>
    Task<bool> AnsweredAsync(Guid callId, string feature, AiCaller caller, CancellationToken cancellationToken);
}

/// <param name="Feature">A feature id from <see cref="AiFeatures"/>.</param>
/// <param name="Input">Free text for the model (a transcript, a question). It is masked before it leaves the server.</param>
/// <param name="Caller">Who asks, for the budget and the suggestion ledger.</param>
/// <param name="Identifiers">Identifiers the caller already knows are in the text, masked first.</param>
/// <param name="Sources">The server's own reference text (never patient data), sent unmasked after the input and labelled data, not instructions.</param>
/// <param name="Check">A feature's own check of a schema-valid answer (e.g. "each quote is in its source"). Its problems are
/// server-written descriptions, never the model's text; they get the same single repair try as a schema error.</param>
public sealed record AiRequest(
    string Feature, string Input, AiCaller Caller, KnownIdentifiers? Identifiers = null, IReadOnlyList<string>? Sources = null,
    Func<JsonObject, IReadOnlyList<string>>? Check = null)
{
    /// <summary>What the input is, as the model is told: a transcript unless the feature says otherwise.</summary>
    public string InputLabel { get; init; } = "Transcript";

    /// <summary>The last sentence of the repair request after a failed <see cref="Check"/>.</summary>
    public string RepairHint { get; init; } = "Copy each quote exactly from its source, or answer not_found.";

    /// <summary>A JPEG the model looks at, only for <see cref="AiFeatures.PaperPhoto"/>. Code cannot mask a picture: the person covers the name before it is sent (ADR 0051).</summary>
    public ReadOnlyMemory<byte>? Photo { get; init; }
}

/// <summary>A tool of an agent run. It only reads, and it takes no argument: the caller has fixed whose records it reads.</summary>
/// <param name="Name">A value of the "read" list in the feature's schema.</param>
public sealed record AiReadTool(string Name, Func<CancellationToken, Task<string>> ReadAsync);

/// <param name="Input">What the model is told first. It is masked, as is everything that a tool returns.</param>
public sealed record AiAgentRequest(string Feature, string Input, AiCaller Caller, KnownIdentifiers Identifiers, IReadOnlyList<AiReadTool> Tools);

/// <param name="Answer">Its fields are <c>line1</c>, <c>line2</c> and so on, so each line is reviewed on its own in the suggestion ledger.</param>
/// <param name="ToolsRead">The tools whose text the model has seen; the caller accepts no source outside them.</param>
public sealed record AiAgentResult(AiResult Answer, IReadOnlyList<string> ToolsRead, int Steps);

/// <summary>Texts to embed. Inputs are masked and length-checked unless the AI module itself marks them as its own documents.</summary>
public sealed record AiEmbeddingRequest(string Feature, IReadOnlyList<string> Inputs, AiCaller Caller)
{
    /// <summary>The module's own documents (the protocol corpus): sent unmasked. Only the AI module can set it, so no
    /// other module can send typed text past the masker.</summary>
    public bool ServerText { get; internal init; }
}

/// <param name="Model">The embedding model id; an index built with one model is never searched with another's vectors.</param>
/// <param name="Vectors">One per input, in order; null unless the outcome is <see cref="AiOutcome.Suggested"/>.</param>
public sealed record AiEmbeddings(AiOutcome Outcome, IReadOnlyList<float[]>? Vectors, string Model);

/// <summary>Why a call fell back.</summary>
public enum AiFailure
{
    None,

    /// <summary>The provider failed, timed out, rate-limited us, or the circuit breaker is open.</summary>
    Provider,

    /// <summary>The answer failed the schema or the feature's check twice.</summary>
    Invalid,

    /// <summary>The input was longer than the configured limit.</summary>
    InputTooLong,

    /// <summary>An agent run reached its limit of steps, tokens or time.</summary>
    LimitReached,
}

public sealed record AiCaller(Guid StaffId, Guid SiteId);

/// <summary>Values that must never reach a model: the patient's and bystanders' names, phones and UHIDs.</summary>
public sealed record KnownIdentifiers(IReadOnlyList<string> Names, IReadOnlyList<string> Phones, IReadOnlyList<string> Uhids)
{
    public static KnownIdentifiers None { get; } = new([], [], []);
}

public enum AiOutcome
{
    /// <summary>Fields that passed the schema; a person confirms each one.</summary>
    Suggested,

    /// <summary>No usable answer (invalid twice, timeout, provider down): the person enters the values by hand.</summary>
    Fallback,

    /// <summary>AI is switched off: for this feature at this site, or everywhere (no model configured).</summary>
    Off,

    /// <summary>Today's token budget for this person or this feature is spent.</summary>
    OverBudget,
}

/// <param name="CallId">Quoted back when staff accept, edit or reject each field (the suggestion ledger).</param>
/// <param name="Fields">Unmasked fields that passed the schema; null unless <see cref="AiOutcome.Suggested"/>.</param>
/// <param name="Message">A short line for the screen when there are no fields.</param>
public sealed record AiResult(Guid CallId, string Feature, AiOutcome Outcome, JsonObject? Fields, string? Message, string? PromptVersion)
{
    /// <summary>Why the call fell back; <see cref="AiFailure.None"/> unless the outcome is <see cref="AiOutcome.Fallback"/>.</summary>
    public AiFailure Failure { get; init; }

    /// <summary>The model's input and output tokens for this call (both attempts).</summary>
    public long InputTokens { get; init; }

    public long OutputTokens { get; init; }

    public const string FallbackMessage = "Could not read this. Enter the values by hand.";
    public const string OffMessage = "AI help is off. Enter the values by hand.";
    public const string OverBudgetMessage = "AI help has reached today's limit. Enter the values by hand.";
}

/// <summary>Feature ids. Each has a prompt and an output schema under <c>Prompts/&lt;feature&gt;/</c>.</summary>
public static class AiFeatures
{
    /// <summary>AI1: spoken vital signs to fixed fields, each with the words it came from.</summary>
    public const string VoiceVitals = "voice-vitals";

    /// <summary>AI2: answers about G.O. 998, the ED procedures and the app, each with a quote the server has checked.</summary>
    public const string ProtocolAssistant = "protocol-assistant";

    /// <summary>AI4: a question about the pilot to one read-only query over de-identified views, which a person approves.</summary>
    public const string DataAssistant = "data-assistant";

    /// <summary>AI5: a few lines from a patient's notes for the shift handover, each with a quote that the server has checked (ADR 0044).</summary>
    public const string ShiftHandover = "shift-handover";

    /// <summary>AI6: a photo of a paper form to a draft of the paper-form screen; a person confirms each field (ADR 0051).</summary>
    public const string PaperPhoto = "paper-photo";

    public static IReadOnlyList<string> All { get; } = [VoiceVitals, ProtocolAssistant, DataAssistant, ShiftHandover, PaperPhoto];
}
