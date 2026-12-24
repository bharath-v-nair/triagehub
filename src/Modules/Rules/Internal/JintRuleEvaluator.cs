using System.Runtime.ExceptionServices;
using System.Text.Json;
using Jint;
using Jint.Runtime;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Rules.Internal;

/// <summary>
/// Runs <c>rules/vendor/json-logic.js</c> and <c>rules/src/evaluator.js</c>, embedded byte for byte, inside Jint.
/// A fresh engine per call keeps calls independent and thread-safe; the parsed scripts are shared.
/// </summary>
internal sealed class JintRuleEvaluator : IRuleEvaluator
{
    private static readonly Prepared<Acornima.Ast.Script> JsonLogic = Prepare("rules/vendor/json-logic.js");
    private static readonly Prepared<Acornima.Ast.Script> Evaluator = Prepare("rules/src/evaluator.js");

    public RuleEvaluation Evaluate(string ruleVersionJson, string inputsJson)
    {
        using var result = JsonDocument.Parse(Checked("evaluate", 1, ruleVersionJson, inputsJson));
        return Read(result.RootElement);
    }

    public IReadOnlyList<RuleEvaluation> EvaluateAll(string ruleVersionJson, IEnumerable<string> inputsJson)
    {
        // In parts, each in its own engine: the memory limit counts everything an engine ever allocated.
        // The parts run side by side, at most 4, so a sign-off does not hold the database for the whole run on one core.
        try
        {
            return [.. inputsJson.Chunk(40).AsParallel().AsOrdered().WithDegreeOfParallelism(4).SelectMany(part =>
            {
                using var results = JsonDocument.Parse(Checked("evaluateAll", part.Length, ruleVersionJson, $"[{string.Join(',', part)}]"));
                return results.RootElement.EnumerateArray().Select(Read).ToList();
            })];
        }
        catch (AggregateException e)
        {
            // Callers see the same exceptions as from a single call.
            ExceptionDispatchInfo.Throw(e.InnerExceptions[0]);
            throw;
        }
    }

    private static string Checked(string function, int cases, string ruleVersionJson, string inputsJson)
    {
        try
        {
            return Call(function, cases, ruleVersionJson, inputsJson);
        }
        catch (JavaScriptException e) when (e.Message.StartsWith("Rule version fails lint", StringComparison.Ordinal))
        {
            throw new RuleVersionInvalidException(e.Message);
        }
        catch (JavaScriptException e)
        {
            throw new ArgumentException($"Rule version or inputs are not valid JSON: {e.Message}", e);
        }
    }

    private static RuleEvaluation Read(JsonElement root) => new(
        root.GetRawText(),
        root.GetProperty("suggestion").GetString()!,
        Strings(root, "firedRules"),
        Strings(root, "screenItems"),
        Strings(root, "alerts"),
        Strings(root, "missingInputs"),
        Strings(root, "invalidInputs"));

    public IReadOnlyList<string> Lint(string ruleVersionJson) =>
        JsonSerializer.Deserialize<string[]>(Call("lint", 1, ruleVersionJson))!;

    private static string Call(string function, int cases, params string[] arguments)
    {
        // The timeout guards against a runaway rule, not speed: each call lints the whole version, and on a busy
        // 2-core CI runner that took just over 2 s. A part with many cases gets more time: 40 cases take 0.4 s on a free
        // machine, and took over 10 s beside three other test hosts.
        var engine = new Engine(options => options
            .TimeoutInterval(TimeSpan.FromSeconds(9 + cases))
            .LimitRecursion(256)
            .LimitMemory(64 * 1024 * 1024));
        engine.Execute(JsonLogic);
        engine.Execute(Evaluator);
        var rules = engine.GetValue("triageRules");
        return engine.Invoke(rules.Get(function), arguments.Cast<object>().ToArray()).AsString();
    }

    private static string[] Strings(JsonElement root, string name) =>
        root.GetProperty(name).EnumerateArray().Select(item => item.GetString()!).ToArray();

    private static Prepared<Acornima.Ast.Script> Prepare(string resource)
    {
        using var stream = typeof(JintRuleEvaluator).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded rule file {resource} is missing.");
        using var reader = new StreamReader(stream);
        return Engine.PrepareScript(reader.ReadToEnd(), resource);
    }
}
