using System.Text.Json.Nodes;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Modules.Integration.Internal;

/// <summary>
/// The visit as a FHIR R4-shaped Bundle, hand-mapped at the edge (ADR 0012): an Encounter (times, disposition), Observations
/// (the final zone, the known vitals as LOINC) and the provisional diagnosis as a Condition. Every resource names the patient
/// by UHID only; while it is pending there is no subject (FHIR has no nulls) and the summary is not sent.
/// </summary>
internal static class FhirVisitSummary
{
    private static readonly (string Input, string Loinc, string Display, string Unit)[] Vitals =
    [
        ("heartRate", "8867-4", "Heart rate", "/min"),
        ("respiratoryRate", "9279-1", "Respiratory rate", "/min"),
        ("systolicBp", "8480-6", "Systolic blood pressure", "mm[Hg]"),
        ("diastolicBp", "8462-4", "Diastolic blood pressure", "mm[Hg]"),
        ("spo2", "59408-5", "Oxygen saturation by pulse oximetry", "%"),
        ("temperatureC", "8310-5", "Body temperature", "Cel"),
        ("gcs", "9269-2", "Glasgow coma score total", "{score}"),
        ("grbsMgDl", "2339-0", "Glucose", "mg/dL"),
    ];

    public static JsonObject Build(VisitSummaryFacts visit, string? uhid)
    {
        var resources = new List<JsonObject>
        {
            new()
            {
                ["resourceType"] = "Encounter",
                ["id"] = visit.ArrivalId.ToString(),
                ["status"] = "finished",
                ["class"] = Coding("http://terminology.hl7.org/CodeSystem/v3-ActCode", "EMER", "emergency"),
                ["period"] = new JsonObject { ["start"] = visit.ArrivedAt.ToString("O"), ["end"] = visit.DispositionAt.ToString("O") },
                ["hospitalization"] = new JsonObject { ["dischargeDisposition"] = Concept("urn:triagehub:disposition", visit.Disposition) },
            },
        };
        if (visit.Zone is { } zone)
        {
            resources.Add(Observation(visit, visit.ZoneAt ?? visit.DispositionAt, "survey", new JsonObject { ["text"] = "Triage zone" }, "valueCodeableConcept",
                Concept("urn:triagehub:zone", zone)));
        }

        foreach (var (input, loinc, display, unit) in Vitals)
        {
            if (visit.Vitals.TryGetValue(input, out var value))
            {
                resources.Add(Observation(visit, visit.VitalsAt ?? visit.DispositionAt, "vital-signs", Concept("http://loinc.org", loinc, display), "valueQuantity",
                    new JsonObject { ["value"] = value, ["unit"] = unit, ["system"] = "http://unitsofmeasure.org", ["code"] = unit }));
            }
        }

        if (!string.IsNullOrWhiteSpace(visit.ProvisionalDiagnosis))
        {
            resources.Add(new JsonObject
            {
                ["resourceType"] = "Condition",
                ["verificationStatus"] = Concept("http://terminology.hl7.org/CodeSystem/condition-ver-status", "provisional"),
                ["code"] = new JsonObject { ["text"] = visit.ProvisionalDiagnosis },
                ["encounter"] = Encounter(visit),
            });
        }

        if (uhid is not null)
        {
            foreach (var resource in resources)
            {
                resource["subject"] = new JsonObject { ["identifier"] = new JsonObject { ["system"] = "urn:ehealth-kerala:uhid", ["value"] = uhid } };
            }
        }

        return new JsonObject { ["resourceType"] = "Bundle", ["type"] = "collection", ["entry"] = new JsonArray([.. resources.Select(r => new JsonObject { ["resource"] = r })]) };
    }

    private static JsonObject Encounter(VisitSummaryFacts visit) => new() { ["reference"] = $"Encounter/{visit.ArrivalId}" };

    private static JsonObject Observation(VisitSummaryFacts visit, DateTimeOffset at, string category, JsonObject code, string valueKey, JsonObject value) => new()
    {
        ["resourceType"] = "Observation",
        ["status"] = "final",
        ["category"] = new JsonArray(Concept("http://terminology.hl7.org/CodeSystem/observation-category", category)),
        ["code"] = code,
        ["encounter"] = Encounter(visit),
        ["effectiveDateTime"] = at.ToString("O"),
        [valueKey] = value,
    };

    private static JsonObject Coding(string system, string code, string? display = null)
    {
        var coding = new JsonObject { ["system"] = system, ["code"] = code };
        if (display is not null)
        {
            coding["display"] = display;
        }

        return coding;
    }

    private static JsonObject Concept(string system, string code, string? display = null) => new() { ["coding"] = new JsonArray(Coding(system, code, display)) };
}
