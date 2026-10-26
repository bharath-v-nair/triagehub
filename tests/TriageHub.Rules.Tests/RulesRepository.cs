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

    public static readonly string RuleVersionJson = Read("v1/rule-set.json");

    public static readonly JsonObject Golden = JsonNode.Parse(Read("golden/v1-cases.json"))!.AsObject();

    public static string Read(string path) => File.ReadAllText(PathOf(path));

    public static string PathOf(string path) => System.IO.Path.Combine(Root, "rules", path);

    public static string Sha256(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));

    public static IEnumerable<JsonObject> Cases => Golden["cases"]!.AsArray().Select(c => c!.AsObject());

    /// <summary>A case's inputs: its base, then <c>set</c>, minus <c>omit</c>; built and serialised in .NET, not copied from the browser.</summary>
    public static string InputsJson(JsonObject golden)
    {
        var inputs = Golden["bases"]![golden["base"]!.GetValue<string>()]!.DeepClone().AsObject();
        foreach (var (key, value) in golden["set"]?.AsObject() ?? [])
        {
            inputs[key] = value?.DeepClone();
        }

        foreach (var key in golden["omit"]?.AsArray() ?? [])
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
