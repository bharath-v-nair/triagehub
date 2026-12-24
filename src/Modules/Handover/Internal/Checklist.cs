using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>One recorded fact. <paramref name="Id"/> is short and unique for the patient; a line of the agent must name one.</summary>
/// <param name="Part">One of <see cref="Parts"/>.</param>
/// <param name="FreeText">A person typed it: it can hold anything, a name or an instruction too.</param>
internal sealed record Fact(string Id, string Part, string Label, string Text, DateTimeOffset? At, bool FreeText = false);

/// <summary>One thing that is still to do, worked out by code from the records.</summary>
/// <param name="Kind">A fixed code; the screen has its words.</param>
internal sealed record ToDo(string Kind, DateTimeOffset? At = null, bool Late = false);

/// <summary>An item that a person wrote at an earlier handover and nobody has closed.</summary>
internal sealed record CarriedItem(Guid Id, Guid ArrivalId, string Text, DateTimeOffset OpenedAt);

internal sealed record PatientSheet(Guid ArrivalId, string Token, string DisplayName, int AgeYears, string Sex, string? Zone, DateTimeOffset ArrivedAt,
    IReadOnlyList<Fact> Facts, IReadOnlyList<string> Missing, IReadOnlyList<ToDo> ToDo, IReadOnlyList<CarriedItem> Carried);

/// <summary>The four fixed parts of the sheet (SBAR). The last one is "still to do": TriageHub never recommends care.</summary>
internal static class Parts
{
    public const string Situation = "situation";
    public const string Background = "background";
    public const string Assessment = "assessment";
    public const string ToDo = "to_do";
}

/// <summary>What the checklist needs of one patient's records, newest first.</summary>
internal sealed record PatientRecords(IReadOnlyList<TriageRow> Triages, IReadOnlyList<NoteRow> Notes, IReadOnlyList<TreatmentRow> Treatments)
{
    public static readonly PatientRecords None = new([], [], []);
}

internal sealed record TriageRow(DateTimeOffset At, string Zone, string Inputs, string? Remark);

internal sealed record NoteRow(DateTimeOffset At, string Findings, string? Diagnosis);

internal sealed record TreatmentRow(DateTimeOffset At, string What, string? DoseRoute);

/// <summary>Records in, sheet out: no database, no clock and no model (ADR 0044 §1).</summary>
internal static class Checklist
{
    /// <summary>The sample procedure asks to tell the doctor before the 24-hour limit of the G.O. (item 10).</summary>
    public static readonly TimeSpan NearLimit = TimeSpan.FromHours(20);

    private const int TriagesShown = 3;

    private static readonly (string Key, string Label, string Unit)[] Vitals =
    [
        ("respiratoryRate", "RR", "/min"), ("spo2", "SpO2", "%"), ("heartRate", "HR", "/min"), ("systolicBp", "BP systolic", "mmHg"),
        ("diastolicBp", "BP diastolic", "mmHg"), ("temperatureC", "Temperature", "°C"), ("avpu", "AVPU", ""), ("gcs", "GCS", ""),
    ];

    /// <summary>The measurements that every patient has at triage; the others are asked only for some.</summary>
    private static readonly string[] Required = ["respiratoryRate", "spo2", "heartRate", "systolicBp", "avpu"];

    public static PatientSheet Build(OpenArrival open, ArrivalCard card, PatientRecords records, IReadOnlyList<CarriedItem> carried, DateTimeOffset now)
    {
        var facts = new List<Fact>();
        var missing = new List<string>();

        for (var i = 0; i < Math.Min(records.Triages.Count, TriagesShown); i++)
        {
            var triage = records.Triages[i];
            using var inputs = JsonDocument.Parse(triage.Inputs);
            var root = inputs.RootElement;
            Add($"T{i + 1}", Parts.Situation, i == 0 ? "Latest triage" : "Earlier triage", $"Zone given: {triage.Zone}", triage.At);
            var measured = Vitals.Select(v => (v.Key, v.Label, v.Unit, Value: Value(root, v.Key))).ToList();
            var text = string.Join(", ", measured.Where(v => v.Value is not null).Select(v => $"{v.Label} {v.Value}{(v.Unit.Length > 0 ? " " + v.Unit : "")}"));
            if (Value(root, "noPulse") == "yes")
            {
                text = text.Length == 0 ? "No pulse" : "No pulse, " + text;
            }

            if (text.Length > 0)
            {
                Add($"V{i + 1}", Parts.Assessment, i == 0 ? "Latest vital signs" : "Earlier vital signs", text, triage.At);
            }

            if (i == 0)
            {
                missing.AddRange(measured.Where(v => v.Value is null && Required.Contains(v.Key)).Select(v => v.Key));
                var ticked = List(root, "complaints").Concat(List(root, "injuries")).Concat(List(root, "mechanism")).ToList();
                if (ticked.Count > 0)
                {
                    Add("C1", Parts.Background, "Ticked at triage", string.Join(", ", ticked.Select(t => t.Replace('_', ' '))), triage.At);
                }

                if (Value(root, "otherComplaint") is { } other)
                {
                    Add("C2", Parts.Background, "Complaint", other, triage.At, true);
                }

                if (ticked.Count == 0 && Value(root, "otherComplaint") is null)
                {
                    missing.Add("complaint");
                }
            }

            if (!string.IsNullOrWhiteSpace(triage.Remark))
            {
                Add($"R{i + 1}", Parts.Background, "Remark at triage", triage.Remark.Trim(), triage.At, true);
            }
        }

        if (records.Triages.Count == 0)
        {
            missing.Add("triage");
        }

        if (records.Notes is [var note, ..])
        {
            using var findings = JsonDocument.Parse(note.Findings);
            foreach (var (section, index) in findings.RootElement.EnumerateObject().Select((s, i) => (s, i)))
            {
                var text = Value(section.Value, "text") ?? (Value(section.Value, "nad") == "yes" ? "No abnormality detected" : null);
                if (text is not null)
                {
                    Add($"N{index + 1}", Parts.Background, $"Doctor's note: {section.Name}", text, note.At, true);
                }
            }

            if (string.IsNullOrWhiteSpace(note.Diagnosis))
            {
                missing.Add("diagnosis");
            }
            else
            {
                Add("D1", Parts.Assessment, "Provisional diagnosis", note.Diagnosis.Trim(), note.At, true);
            }
        }
        else
        {
            missing.Add("doctor_note");
        }

        foreach (var (treatment, index) in records.Treatments.Select((t, i) => (t, i)))
        {
            Add($"M{index + 1}", Parts.Background, "Given", treatment.DoseRoute is { Length: > 0 } dose ? $"{treatment.What}, {dose}" : treatment.What, treatment.At, true);
        }

        if (open.Decision is { } decision)
        {
            Add("X1", Parts.Situation, "Doctor's decision", decision.Kind.Replace('_', ' '), decision.At);
        }

        return new PatientSheet(open.ArrivalId, card.Token, card.DisplayName, card.AgeYears, card.Sex, open.Zone, card.ArrivedAt, facts, missing, Next(open, card, now), carried);

        void Add(string id, string part, string label, string text, DateTimeOffset? at, bool freeText = false) => facts.Add(new Fact(id, part, label, text, at, freeText));
    }

    /// <summary>What is still open, most urgent first. A state that this code does not know adds nothing and hides nothing.</summary>
    private static List<ToDo> Next(OpenArrival open, ArrivalCard card, DateTimeOffset now)
    {
        var next = new List<ToDo>();
        var dead = open.Decision?.Kind is "died_in_ed" or "brought_dead";
        if (open.Status == "awaiting_death_confirmation")
        {
            next.Add(new ToDo("no_signs_of_life", card.ArrivedAt, true));
        }

        if (open.Alert is not null && !dead)
        {
            next.Add(new ToDo("alert", null, true));
        }

        if (open.Zone is null && open.Decision is null)
        {
            next.Add(new ToDo("triage", card.ArrivedAt, true));
        }

        if (open.FirstDoctorAt is null && open.Decision is null)
        {
            next.Add(new ToDo("doctor", card.ArrivedAt, open.Zone == "red"));
        }

        if (open.RetriageDueAt is { } due)
        {
            next.Add(new ToDo("retriage", due, due <= now));
        }

        if (open.PresumedLeft)
        {
            next.Add(new ToDo("hall_check", open.LastCalledAt, true));
        }

        if (open.MlcStatus == "possible")
        {
            next.Add(new ToDo("mlc"));
        }

        if (open.Decision is { } decision)
        {
            next.Add(new ToDo(decision.Kind.StartsWith("admitted", StringComparison.Ordinal) ? "bed" : "leave", decision.At));
        }
        else if (now - card.ArrivedAt >= NearLimit)
        {
            next.Add(new ToDo("near_24h", card.ArrivedAt.AddHours(24), now - card.ArrivedAt >= TimeSpan.FromHours(24)));
        }

        return next;
    }

    /// <summary>
    /// A hash of what was read, without what only the clock changes: the same records give the same value a minute later, and
    /// any new record, patient or item gives another one.
    /// </summary>
    public static string Fingerprint(IEnumerable<PatientSheet> patients, IEnumerable<CarriedItem> left)
    {
        var text = JsonSerializer.Serialize(new
        {
            patients = patients.OrderBy(p => p.ArrivalId).Select(p => new
            {
                p.ArrivalId,
                p.Token,
                p.DisplayName,
                p.AgeYears,
                p.Sex,
                p.Zone,
                p.Facts,
                p.Missing,
                toDo = p.ToDo.Where(t => t.Kind != "near_24h").Select(t => new { t.Kind, t.At }),
                items = p.Carried.Select(c => c.Id),
            }),
            left = left.Select(c => c.Id).Order(),
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>A value as words: null when it is not there, is blank or is an answer "no" of a tick box.</summary>
    private static string? Value(JsonElement root, string key) => root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var value) ? null : value.ValueKind switch
    {
        JsonValueKind.Number => value.GetDecimal().ToString(CultureInfo.InvariantCulture),
        JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!.Trim(),
        JsonValueKind.True => "yes",
        _ => null,
    };

    private static IEnumerable<string> List(JsonElement root, string key) =>
        root.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)]
            : [];
}
