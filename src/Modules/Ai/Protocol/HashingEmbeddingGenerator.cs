using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace TriageHub.Modules.Ai.Protocol;

/// <summary>
/// A local, deterministic embedder for Replay and Record modes (ADR 0031): word and character-trigram feature hashing
/// into <see cref="Dimensions"/> numbers, L2-normalised. It needs no key and no network, so CI and the hosted demo retrieve
/// the same chunks every run, and recorded conversations replay exactly. It is lexical, not semantic: retrieval numbers
/// measured on it are labelled with its name, never presented as the production embedder's.
/// </summary>
internal sealed partial class HashingEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    public const int Dimensions = 768;
    public const string ModelId = "hashing-v1";

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "do", "does", "for", "from", "how", "i", "if", "in", "is", "it",
        "my", "of", "on", "or", "should", "the", "this", "to", "what", "when", "which", "who", "with", "we", "you",
        // Words in nearly every chunk of an ED corpus carry no signal (a hashing embedder has no inverse document frequency).
        "patient", "patients", "make", "makes", "need", "needs",
    };

    private readonly EmbeddingGeneratorMetadata _metadata = new("hashing", null, ModelId, Dimensions);

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var embeddings = new GeneratedEmbeddings<Embedding<float>>(values.Select(v => new Embedding<float>(Embed(v)) { ModelId = ModelId }));
        return Task.FromResult(embeddings);
    }

    public static float[] Embed(string text)
    {
        var vector = new float[Dimensions];
        foreach (var word in Word().Matches(text.ToLowerInvariant()).Select(m => m.Value))
        {
            if (StopWords.Contains(word))
            {
                continue;
            }

            Add(vector, "w:" + word, 1.0f);
            var padded = $"#{word}#";
            for (var i = 0; i + 3 <= padded.Length; i++)
            {
                Add(vector, "t:" + padded.Substring(i, 3), 0.35f);
            }
        }

        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        if (norm > 0)
        {
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] /= norm;
            }
        }

        return vector;
    }

    private static void Add(float[] vector, string feature, float weight)
    {
        var hash = Fnv1a(feature);
        vector[(int)(hash % Dimensions)] += (hash & 0x8000_0000) == 0 ? weight : -weight;
    }

    private static uint Fnv1a(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 16777619u;
        }

        return hash;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(EmbeddingGeneratorMetadata) ? _metadata
        : serviceKey is null && serviceType.IsInstanceOfType(this) ? this
        : null;

    public void Dispose()
    {
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
