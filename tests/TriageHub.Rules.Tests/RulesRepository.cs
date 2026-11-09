using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.Modules.Rules;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Rules.Tests;

/// <summary>The shared <c>rules/</c> package (rule version, golden cases, result snapshot) and the evaluator as the host registers it.</summary>
internal static class RulesRepository
{
    public static readonly string Root = FindRoot();

    public static readonly IRuleEvaluator Evaluator = new ServiceCollection()
        .AddRulesModule(new ConfigurationBuilder().Build())
        .BuildServiceProvider()
        .GetRequiredService<IRuleEvaluator>();

    /// <summary>Every published rule version; each keeps its own golden cases and result snapshot (ADR 0007: versions are immutable).</summary>
    public static readonly string[] Versions = ["v1", "v2"];

    public static string RuleVersionJson(string version) => Read($"{version}/rule-set.json");

    public static JsonObject Golden(string version) => JsonNode.Parse(Read($"golden/{version}-cases.json"))!.AsObject();

    public static string Read(string path) => File.ReadAllText(PathOf(path));

    public static string PathOf(string path) => System.IO.Path.Combine(Root, "rules", path);

    public static string Sha256(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));

    public static IEnumerable<JsonObject> Cases(JsonObject golden) => golden["cases"]!.AsArray().Select(c => c!.AsObject());

    /// <summary>A case's inputs: its base, then <c>set</c>, minus <c>omit</c>; built and serialised in .NET, not copied from the browser.</summary>
    public static string InputsJson(JsonObject golden, JsonObject @case)
    {
        var inputs = golden["bases"]![@case["base"]!.GetValue<string>()]!.DeepClone().AsObject();
        foreach (var (key, value) in @case["set"]?.AsObject() ?? [])
        {
            inputs[key] = value?.DeepClone();
        }

        foreach (var key in @case["omit"]?.AsArray() ?? [])
        {
            inputs.Remove(key!.GetValue<string>());
        }

        return inputs.ToJsonString();
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "TriageHub.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("TriageHub.slnx not found above the test output folder.");
    }
}
