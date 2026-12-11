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
}

/// <param name="Feature">A feature id from <see cref="AiFeatures"/>.</param>
/// <param name="Input">Free text for the model (a transcript, a question). It is masked before it leaves the server.</param>
/// <param name="Caller">Who asks, for the budget and the suggestion ledger.</param>
/// <param name="Identifiers">Identifiers the caller already knows are in the text, masked first.</param>
public sealed record AiRequest(string Feature, string Input, AiCaller Caller, KnownIdentifiers? Identifiers = null);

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
    public const string FallbackMessage = "Could not read this. Enter the values by hand.";
    public const string OffMessage = "AI help is off. Enter the values by hand.";
    public const string OverBudgetMessage = "AI help has reached today's limit. Enter the values by hand.";
}

/// <summary>Feature ids. Each has a prompt and an output schema under <c>Prompts/&lt;feature&gt;/</c>.</summary>
public static class AiFeatures
{
    /// <summary>AI1: spoken vital signs to fixed fields, each with the words it came from.</summary>
    public const string VoiceVitals = "voice-vitals";

    public static IReadOnlyList<string> All { get; } = [VoiceVitals];
}
