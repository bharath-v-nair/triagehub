using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Modules.Ai.Protocol;

internal sealed class ProtocolPassages(ProtocolSearch search, AiOptions options) : IProtocolPassages
{
    public async Task<IReadOnlyList<ProtocolPassage>> FindAsync(AiCaller caller, string words, CancellationToken cancellationToken)
    {
        var index = options.EmbeddingModelFor();
        await search.EnsureTextAsync(caller, index, cancellationToken);
        var found = await search.SearchAsync(caller, index, words, questionVector: null, ProtocolAssistant.TopChunks, cancellationToken);
        return [.. found.Select(c => new ProtocolPassage(c.DocTitle, c.Heading, c.Sample, c.Body))];
    }
}

internal sealed class TextMasker : ITextMasker
{
    public string Mask(string text, KnownIdentifiers identifiers) => PiiMasker.Mask(text, identifiers).Text;
}
