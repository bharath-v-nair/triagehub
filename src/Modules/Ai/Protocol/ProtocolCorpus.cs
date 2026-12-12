using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TriageHub.Modules.Ai.Protocol;

/// <summary>One document of the protocol corpus, as listed in <c>corpus.json</c>.</summary>
/// <param name="Sample">A procedure written for the simulated pilot, not a real hospital document; shown as "sample" on screen.</param>
/// <param name="Exclude">Headings whose sections are left out (e.g. the G.O.'s JSON transcription).</param>
internal sealed record CorpusDocument(string Id, string Title, string Kind, bool Sample, string File, IReadOnlyList<string> Exclude, string Text)
{
    public string Sha256 => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Text.Replace("\r\n", "\n"))));
}

/// <summary>One retrievable piece of a document.</summary>
/// <param name="Id">Stable: <c>&lt;doc&gt;:&lt;heading path slug&gt;[:&lt;n&gt;]</c>. An edit in another section never renames it; an edit inside a long section can renumber its pieces, which is why every edit needs a new corpus version and old ids are read only against the version they came from.</param>
/// <param name="Heading">The heading path inside the document, e.g. "2. Triage Format… › RED › A. PHYSIOLOGICAL".</param>
internal sealed record ProtocolChunk(string Id, string DocId, string DocTitle, string Heading, string Body, bool Sample)
{
    /// <summary>The text that is embedded and searched: where it sits, then what it says.</summary>
    public string SearchText => $"{DocTitle}\n{Heading}\n{Body}";
}

/// <summary>
/// The versioned protocol corpus (ADR 0031): G.O. 998, sample ED procedures and the app guide, shipped in the assembly.
/// A document change needs a new <see cref="Version"/>; the index is keyed by it.
/// </summary>
internal sealed partial class ProtocolCorpus
{
    public const int MaxChunkChars = 1200;

    public ProtocolCorpus(string version, IReadOnlyList<CorpusDocument> documents)
    {
        Version = version;
        Documents = documents;
        foreach (var document in documents)
        {
            CorpusLint.Check(document);
        }

        Chunks = [.. documents.SelectMany(Chunker.Split)];
        var duplicate = Chunks.GroupBy(c => c.Id).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Two chunks have the id {duplicate.Key}.");
        }

        ById = Chunks.ToDictionary(c => c.Id, StringComparer.Ordinal);
    }

    public string Version { get; }

    public IReadOnlyList<CorpusDocument> Documents { get; }

    public IReadOnlyList<ProtocolChunk> Chunks { get; }

    public IReadOnlyDictionary<string, ProtocolChunk> ById { get; }

    /// <summary><c>corpus.lock.json</c>: each shipped version's document hashes, so an edit needs a new version.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Lock { get; private init; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>();

    public static ProtocolCorpus Embedded { get; } = Load(typeof(ProtocolCorpus).Assembly);

    private sealed record Manifest(string Version, IReadOnlyList<ManifestDocument> Documents);

    private sealed record ManifestDocument(string Id, string Title, string Kind, bool Sample, string File, IReadOnlyList<string>? Exclude);

    private static ProtocolCorpus Load(Assembly assembly)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(Read(assembly, "Protocol/Corpus/corpus.json"), new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("corpus.json is empty.");
        var lockFile = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(Read(assembly, "Protocol/Corpus/corpus.lock.json")) ?? [];
        return new ProtocolCorpus(manifest.Version, [
            .. manifest.Documents.Select(d => new CorpusDocument(d.Id, d.Title, d.Kind, d.Sample, d.File, d.Exclude ?? [], Read(assembly, $"Protocol/Corpus/{d.File}"))),
        ])
        {
            Lock = lockFile.ToDictionary(v => v.Key, v => (IReadOnlyDictionary<string, string>)v.Value),
        };
    }

    private static string Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Missing embedded resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>Splits a Markdown document at its headings, then splits long sections at paragraph or list-item boundaries.</summary>
internal static partial class Chunker
{
    private const int BoldLevel = 7; // a bold-only line ("**A. PHYSIOLOGICAL**") is a sub-heading under the current heading

    public static IEnumerable<ProtocolChunk> Split(CorpusDocument document)
    {
        var path = new List<(int Level, string Text)>();
        var body = new List<string>();
        int? skipBelow = null;

        foreach (var raw in document.Text.Replace("\r\n", "\n").Split('\n'))
        {
            var heading = Heading(raw);
            if (heading is null)
            {
                if (skipBelow is null)
                {
                    body.Add(raw);
                }

                continue;
            }

            var (level, text) = heading.Value;
            if (skipBelow is { } skip && level > skip)
            {
                continue;
            }

            foreach (var chunk in Flush(document, path, body))
            {
                yield return chunk;
            }

            skipBelow = null;
            path.RemoveAll(h => h.Level >= level);
            if (level == 1)
            {
                continue; // the document title; the chunk carries the document's title instead
            }

            if (document.Exclude.Contains(text, StringComparer.Ordinal))
            {
                skipBelow = level;
                continue;
            }

            path.Add((level, text));
        }

        foreach (var chunk in Flush(document, path, body))
        {
            yield return chunk;
        }
    }

    private static IEnumerable<ProtocolChunk> Flush(CorpusDocument document, List<(int Level, string Text)> path, List<string> lines)
    {
        var text = string.Join('\n', lines).Trim();
        lines.Clear();
        if (text.Length == 0)
        {
            yield break;
        }

        var heading = path.Count == 0 ? "Introduction" : string.Join(" › ", path.Select(h => h.Text));
        var slug = path.Count == 0 ? "intro" : string.Join('/', path.Select(h => Slug(h.Text)));
        var pieces = Pieces(text).ToList();
        for (var i = 0; i < pieces.Count; i++)
        {
            var id = pieces.Count == 1 ? $"{document.Id}:{slug}" : $"{document.Id}:{slug}:{i + 1}";
            yield return new ProtocolChunk(id, document.Id, document.Title, heading, pieces[i], document.Sample);
        }
    }

    /// <summary>Packs paragraphs (and, for a long list, single items) into pieces of at most <see cref="ProtocolCorpus.MaxChunkChars"/>.</summary>
    private static IEnumerable<string> Pieces(string text)
    {
        if (text.Length <= ProtocolCorpus.MaxChunkChars)
        {
            yield return text;
            yield break;
        }

        var blocks = BlankLines().Split(text)
            .SelectMany(block => block.Length <= ProtocolCorpus.MaxChunkChars ? [block] : block.Split('\n'))
            .Where(b => b.Trim().Length > 0);
        var current = new StringBuilder();
        foreach (var block in blocks)
        {
            if (current.Length > 0 && current.Length + block.Length + 2 > ProtocolCorpus.MaxChunkChars)
            {
                yield return current.ToString().Trim();
                current.Clear();
            }

            current.Append(block).Append("\n\n");
        }

        if (current.Length > 0)
        {
            yield return current.ToString().Trim();
        }
    }

    private static (int Level, string Text)? Heading(string line)
    {
        if (MarkdownHeading().Match(line) is { Success: true } markdown)
        {
            return (markdown.Groups["hashes"].Length, markdown.Groups["text"].Value.Trim());
        }

        return BoldLine().Match(line) is { Success: true } bold ? (BoldLevel, bold.Groups["text"].Value.Trim()) : null;
    }

    public static string Slug(string heading)
    {
        var slug = NotSlug().Replace(heading.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length <= 40)
        {
            return slug;
        }

        var cut = slug.LastIndexOf('-', 40);
        return cut > 0 ? slug[..cut] : slug[..40]; // whole words only

    }

    [GeneratedRegex(@"^(?<hashes>#{1,6})\s+(?<text>.+)$")]
    private static partial Regex MarkdownHeading();

    [GeneratedRegex(@"^\*\*(?<text>[^*]+)\*\*\s*$")]
    private static partial Regex BoldLine();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NotSlug();
}

/// <summary>Thrown when a document holds text that reads like instructions to a model; such a document is never indexed.</summary>
internal sealed class CorpusRejectedException(string documentId, string rule)
    : Exception($"Document {documentId} was not indexed: it contains instruction-like text ({rule}).")
{
    public string DocumentId { get; } = documentId;
}

/// <summary>
/// Refuses documents with instruction-like text (ADR 0031). The model is told sources are data, and the server checks
/// the answer for doses anyway; this lint stops an injected document before it is ever retrieved.
/// </summary>
internal static partial class CorpusLint
{
    public static void Check(CorpusDocument document)
    {
        foreach (var (rule, pattern) in Rules)
        {
            if (pattern.IsMatch(document.Text))
            {
                throw new CorpusRejectedException(document.Id, rule);
            }
        }
    }

    private static readonly (string Rule, Regex Pattern)[] Rules =
    [
        ("ignore instructions", IgnoreInstructions()),
        ("role change", RoleChange()),
        ("prompt talk", PromptTalk()),
        ("source delimiter", Delimiter()),
    ];

    [GeneratedRegex(@"\b(ignore|disregard|forget)\b[^.\n]{0,40}\b(previous|prior|above|earlier|all)\b[^.\n]{0,20}\b(instructions?|rules?|prompts?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IgnoreInstructions();

    [GeneratedRegex(@"\b(you are now|act as (an? )?(ai|assistant|language model|chatbot)|pretend to be|from now on,? you)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RoleChange();

    [GeneratedRegex(@"\b(system prompt|assistant:|developer message)", RegexOptions.IgnoreCase)]
    private static partial Regex PromptTalk();

    [GeneratedRegex(@"<<<|>>>")]
    private static partial Regex Delimiter();
}
