namespace TriageHub.Modules.Ai.Contracts;

/// <summary>Takes identifiers out of a text that goes to an AI client outside the gateway (ADR 0044 §9): the gateway's own masker.</summary>
public interface ITextMasker
{
    /// <summary>The text with each known or recognised identifier replaced by a word such as <c>[NAME_1]</c>.</summary>
    string Mask(string text, KnownIdentifiers identifiers);
}

/// <summary>A passage of the hospital's protocol documents. <paramref name="Sample"/>: a sample procedure, not an official one.</summary>
public sealed record ProtocolPassage(string Document, string Section, bool Sample, string Text);

/// <summary>Finds passages of the protocol documents by their words. No model is called, also not for the index, so it works with AI off.</summary>
public interface IProtocolPassages
{
    Task<IReadOnlyList<ProtocolPassage>> FindAsync(AiCaller caller, string words, CancellationToken cancellationToken);
}
