using System.Text.Json.Nodes;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Paper.Internal;

/// <summary>What the rules say about a paper form: stored beside the written zone, never in its place (ADR 0045).</summary>
/// <param name="Missing">What the rules needed and the paper did not say.</param>
internal sealed record RuleResult(string? Zone, Guid? VersionId, IReadOnlyList<string> Missing);

internal sealed class PaperRules(IRuleVersions versions, IRuleEvaluator evaluator)
{
    private static readonly string[] Urgency = ["green", "incomplete", "yellow", "red"];

    /// <summary>Null when the hospital has no rule version at all. A form that shows no triage has no zone.</summary>
    /// <param name="versionId">The version of the first entry: a later entry of the same form is judged by the same rules.</param>
    public async Task<RuleResult?> EvaluateAsync(Guid siteId, PaperValues form, Guid? versionId, DateTimeOffset now, CancellationToken cancel)
    {
        if (!form.Triaged)
        {
            return new(null, null, []);
        }

        // The hospital may have had no version yet while it worked on paper: then the one in effect today.
        var at = form.ExaminedAt ?? form.ArrivedAt ?? new DateTimeOffset(form.Day!.Value.ToDateTime(new TimeOnly(12, 0)), new TimeSpan(5, 30, 0)).ToUniversalTime();
        if (((versionId is { } known ? await versions.FindAsync(known, cancel) : null) ?? await versions.InEffectAsync(siteId, at, cancel) ?? await versions.InEffectAsync(siteId, now, cancel)) is not { } version)
        {
            return null;
        }

        var result = evaluator.Evaluate(version.Definition, Inputs(form).ToJsonString());
        var zone = result.Suggestion;
        var ticked = form.Ticked ?? [];
        // A box that stands for a measured value counts as ticked: the number behind it is often not on the paper.
        var boxes = ticked.Any(FormItems.RedFindings.Contains) ? "red" : ticked.Contains("v_on_avpu_or_gcs_13_or_14") ? "yellow" : "green";
        return new(Array.IndexOf(Urgency, boxes) > Array.IndexOf(Urgency, zone) ? boxes : zone, version.Id, result.MissingInputs);
    }

    private static JsonObject Inputs(PaperValues form)
    {
        var ticked = form.Ticked ?? [];
        var inputs = new JsonObject
        {
            ["complaints"] = List(ticked.Where(FormItems.Complaints.Contains)),
            ["injuries"] = List(ticked.Where(FormItems.Injuries.Contains)),
            ["mechanism"] = List(ticked.Where(FormItems.Mechanism.Contains)),
        };
        // A blank is left out, which the rules read as "not known".
        void Add(string name, JsonNode? value)
        {
            if (value is not null)
            {
                inputs[name] = value;
            }
        }

        Add("ageMonths", form.AgeMonths);
        Add("sex", form.Sex);
        Add("respiratoryRate", form.RespiratoryRate);
        Add("spo2", form.Spo2);
        Add("heartRate", form.HeartRate);
        Add("systolicBp", form.SystolicBp);
        Add("diastolicBp", form.DiastolicBp);
        Add("avpu", form.Avpu);
        Add("gcs", form.Gcs);
        Add("singleBreathCount", form.SingleBreathCount);
        Add("temperatureC", form.TemperatureC);
        Add("grbsMgDl", form.GrbsMgDl);
        Add("stridor", ticked.Contains("noisy_breathing_stridor") ? true : null);
        Add("airway", ticked.Contains("patent_airway") ? "patent" : null);
        Add("pregnancy", ticked.Contains("pregnancy_with_injury") ? "pregnant" : null);
        if (ticked.Any(t => t.StartsWith("cervical_spine_injury", StringComparison.Ordinal)) || form.SingleBreathCount is not null)
        {
            inputs["cervicalSpine"] = "suspected"; // rule version 2
            inputs["cervicalSpineInjury"] = true; // rule version 1
        }

        return inputs;
    }

    private static JsonArray List(IEnumerable<string> items) => [.. items.Select(i => JsonValue.Create(i))];
}
