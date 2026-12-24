namespace TriageHub.Modules.Rules.Contracts;

/// <summary>
/// Evaluates a rule version against triage inputs with the same json-logic-js and evaluator code the browser runs (ADR 0007).
/// Both arguments are JSON text and are parsed inside the engine, so absent keys and explicit nulls behave as on the device (ADR 0015 B1).
/// </summary>
public interface IRuleEvaluator
{
    /// <exception cref="RuleVersionInvalidException">The rule version fails the publish lint.</exception>
    RuleEvaluation Evaluate(string ruleVersionJson, string inputsJson);

    /// <summary>One result per input, in order: many inputs against one version, which is linted once.</summary>
    /// <exception cref="RuleVersionInvalidException">The rule version fails the publish lint.</exception>
    IReadOnlyList<RuleEvaluation> EvaluateAll(string ruleVersionJson, IEnumerable<string> inputsJson);

    /// <summary>Publish checks: restricted operators, null guards, no truthiness tests. Empty when the rule version passes.</summary>
    IReadOnlyList<string> Lint(string ruleVersionJson);
}

/// <param name="Json">The evaluator's exact output; byte-identical to the browser's for the same rule version and inputs.</param>
/// <param name="Suggestion"><c>red</c>, <c>yellow</c>, <c>green</c> or <c>incomplete</c>; never black.</param>
public sealed record RuleEvaluation(
    string Json,
    string Suggestion,
    IReadOnlyList<string> FiredRules,
    IReadOnlyList<string> ScreenItems,
    IReadOnlyList<string> Alerts,
    IReadOnlyList<string> MissingInputs,
    IReadOnlyList<string> InvalidInputs);

public sealed class RuleVersionInvalidException(string message) : Exception(message);
