using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>A versioned prompt and its output schema: <c>Prompts/&lt;feature&gt;/v&lt;n&gt;.md</c> and <c>v&lt;n&gt;.schema.json</c>.</summary>
/// <param name="Hash">SHA-256 of the prompt and schema text; <c>Prompts/prompts.lock.json</c> pins it, so an edit needs a new version.</param>
internal sealed record Prompt(string Feature, int Version, string Text, OutputSchema Schema, string Hash)
{
    /// <summary>The prompt id on traces and recordings, e.g. <c>voice-vitals@v1</c>.</summary>
    public string Id => $"{Feature}@v{Version}";

    public string VersionLabel => $"v{Version}";
}

/// <summary>Every prompt shipped in this assembly. The highest version of a feature is the one in use.</summary>
internal sealed partial class PromptCatalog
{
    private readonly Dictionary<string, Prompt> _active;

    private PromptCatalog(IReadOnlyList<Prompt> all)
    {
        All = all;
        _active = all.GroupBy(p => p.Feature).ToDictionary(g => g.Key, g => g.MaxBy(p => p.Version)!, StringComparer.Ordinal);
    }

    public static PromptCatalog Embedded { get; } = Load(typeof(PromptCatalog).Assembly);

    public IReadOnlyList<Prompt> All { get; }

    public IReadOnlyDictionary<string, string> Lock { get; private init; } = new Dictionary<string, string>();

    public Prompt Active(string feature) =>
        _active.TryGetValue(feature, out var prompt) ? prompt : throw new ArgumentException($"No prompt for AI feature '{feature}'.", nameof(feature));

    private static PromptCatalog Load(Assembly assembly)
    {
        var prompts = new List<Prompt>();
        foreach (var name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            if (PromptResource().Match(name) is not { Success: true } match)
            {
                continue;
            }

            var text = Read(assembly, name);
            var schemaText = Read(assembly, $"Prompts/{match.Groups["feature"].Value}/v{match.Groups["version"].Value}.schema.json");
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalise(text) + "\n---\n" + Normalise(schemaText))));
            prompts.Add(new Prompt(match.Groups["feature"].Value, int.Parse(match.Groups["version"].Value), text.Trim(), OutputSchema.Parse(JsonNode.Parse(schemaText)!), hash));
        }

        var lockFile = JsonNode.Parse(Read(assembly, "Prompts/prompts.lock.json"))!.AsObject();
        return new PromptCatalog(prompts) { Lock = lockFile.ToDictionary(p => p.Key, p => p.Value!.GetValue<string>()) };
    }

    // Line endings must not change the hash (git on Windows checks out CRLF).
    private static string Normalise(string text) => text.Replace("\r\n", "\n").Trim();

    private static string Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Missing embedded resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"^Prompts/(?<feature>[a-z0-9-]+)/v(?<version>[1-9][0-9]*)\.md$")]
    private static partial Regex PromptResource();
}
