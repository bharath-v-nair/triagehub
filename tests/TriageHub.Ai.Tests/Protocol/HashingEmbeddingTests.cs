using TriageHub.Modules.Ai.Protocol;

namespace TriageHub.Ai.Tests.Protocol;

/// <summary>The local embedder used in Replay and Record modes (ADR 0031).</summary>
public class HashingEmbeddingTests
{
    [Fact]
    public void Vectors_are_deterministic_normalised_and_768_long()
    {
        var a = HashingEmbeddingGenerator.Embed("How often do I re-triage a Yellow patient?");
        var b = HashingEmbeddingGenerator.Embed("How often do I re-triage a Yellow patient?");

        Assert.Equal(HashingEmbeddingGenerator.Dimensions, a.Length);
        Assert.Equal(a, b);
        Assert.Equal(1.0, Math.Sqrt(a.Sum(x => (double)x * x)), 3);
    }

    [Fact]
    public void Related_text_is_closer_than_unrelated_text()
    {
        var question = HashingEmbeddingGenerator.Embed("re-triage interval for yellow zone patients");
        var related = HashingEmbeddingGenerator.Embed("Yellow zone: re-triage at least every 30 minutes while the patient waits");
        var unrelated = HashingEmbeddingGenerator.Embed("The tablets run on battery for about four hours during a power cut");

        Assert.True(Cosine(question, related) > Cosine(question, unrelated) + 0.1);
    }

    [Fact]
    public async Task It_works_as_a_microsoft_extensions_ai_embedding_generator()
    {
        using var generator = new HashingEmbeddingGenerator();

        var embeddings = await generator.GenerateAsync(["one", "two"], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, embeddings.Count);
        Assert.Equal(HashingEmbeddingGenerator.ModelId, embeddings[0].ModelId);
    }

    private static double Cosine(float[] a, float[] b) => a.Zip(b).Sum(p => (double)p.First * p.Second);
}
