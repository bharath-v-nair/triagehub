using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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

/// <summary>An open item of a patient who has left: it says whose it is, so a person can act on it.</summary>
internal sealed record LeftItem(Guid Id, Guid ArrivalId, string Token, string DisplayName, string Text, DateTimeOffset OpenedAt);

internal sealed record PatientSheet(Guid ArrivalId, string Token, string DisplayName, int AgeYears, string Sex, string? Zone, DateTimeOffset ArrivedAt,
    IReadOnlyList<Fact> Facts, IReadOnlyList<string> Missing, IReadOnlyList<ToDo> ToDo, IReadOnlyList<CarriedItem> Carried)
{
    /// <summary>Every record read for this patient, shown or not, for the fingerprint only.</summary>
    [JsonIgnore]
    public string Records { get; init; } = "";
}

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
        ("grbsMgDl", "GRBS", "mg/dL"), ("singleBreathCount", "Single breath count", ""), ("fetalHeartRate", "Fetal heart rate", "/min"),
    ];

    /// <summary>The measurements that every patient has at triage; the others are asked only for some.</summary>
    private static readonly string[] Required = ["respiratoryRate", "spo2", "heartRate", "systolicBp", "temperatureC", "avpu"];

    /// <summary>Inputs with a place of their own on the sheet, or that say nothing alone. Every other input is a finding.</summary>
    private static readonly HashSet<string> NotFindings =
        [.. Vitals.Select(v => v.Key), "complaints", "injuries", "mechanism", "otherComplaint", "drugAllergy", "noPulse", "temperatureUnit", "ageMonths", "sex"];

    /// <summary>Answers that say "nothing found". "unknown" and "not_assessed" are not here: they are shown.</summary>
    private static readonly string[] NothingFound = ["no", "patent", "not_applicable", "not_pregnant"];

    public static PatientSheet Build(OpenArrival open, ArrivalCard card, PatientRecords records, IReadOnlyList<CarriedItem> carried, DateTimeOffset now)
    {
        var facts = new List<Fact>();
        var missing = new List<string>();
        for (var i = 0; i < Math.Min(records.Triages.Count, TriagesShown); i++)
        {
            AddTriage(records.Triages[i], i);
        }

        if (records.Triages is [var newest, ..])
        {
            // The board can show a more urgent zone than the nurse gave: say so, and say what the rules said.
            if (open.Zone is not null && open.Zone != newest.Zone)
            {
                Add("B1", Parts.Situation, "Zone on the board", $"{open.Zone}, more urgent than the zone given", newest.At);
            }

            if ((open.RulesZones ?? []).Append(open.Alert?.ServerZone).OfType<string>().Distinct().Where(z => z != newest.Zone).ToList() is { Count: > 0 } others)
            {
                Add("B2", Parts.Situation, "Zone of the rules", string.Join(", ", others), newest.At);
            }

            AddComplaint(records.Triages);
        }
        else
        {
            missing.Add("triage");
        }

        if (open.Alert is { } alert)
        {
            Add("B3", Parts.Situation, "Alert not answered", string.Join(", ", alert.Reasons.Select(Words)), null);
        }

        AddNotes(records.Notes);
        foreach (var (treatment, index) in records.Treatments.Select((t, i) => (t, i)))
        {
            Add($"M{index + 1}", Parts.Background, "Given", treatment.DoseRoute is { Length: > 0 } dose ? $"{treatment.What}, {dose}" : treatment.What, treatment.At, true);
        }

        if (open.MlcStatus != "none")
        {
            Add("L1", Parts.Situation, "Medico-legal case", Words(open.MlcStatus), null);
        }

        if (open.Decision is { } decision)
        {
            Add("X1", Parts.Situation, "Doctor's decision", Words(decision.Kind), decision.At);
        }

        return new PatientSheet(open.ArrivalId, card.Token, card.DisplayName, card.AgeYears, card.Sex, open.Zone, card.ArrivedAt, facts, missing, Next(open, card, now), carried)
        {
            Records = JsonSerializer.Serialize(new { records.Triages, records.Notes, records.Treatments, open.Status, open.Alert, open.RulesZones, open.MlcStatus, open.Decision, open.FirstDoctorAt }),
        };

        void Add(string id, string part, string label, string text, DateTimeOffset? at, bool freeText = false) => facts.Add(new Fact(id, part, label, text, at, freeText));

        void AddTriage(TriageRow triage, int i)
        {
            using var inputs = JsonDocument.Parse(triage.Inputs);
            var root = inputs.RootElement;
            var age = i == 0 ? "Latest" : "Earlier";
            Add($"T{i + 1}", Parts.Situation, $"{age} triage", $"Zone given: {triage.Zone}", triage.At);
            List<string> measured = [.. Vitals.Where(v => Value(root, v.Key) is not null).Select(v => $"{v.Label} {Value(root, v.Key)} {v.Unit}".TrimEnd())];
            if (Value(root, "noPulse") == "yes")
            {
                measured.Insert(0, "No pulse");
            }

            if (measured.Count > 0)
            {
                Add($"V{i + 1}", Parts.Assessment, $"{age} vital signs", string.Join(", ", measured), triage.At);
            }

            // An input that this code does not know is shown under its own name: nothing recorded is left out in silence.
            List<string> findings = root.ValueKind != JsonValueKind.Object ? [] : [.. root.EnumerateObject()
                .Where(p => !NotFindings.Contains(p.Name))
                .Select(p => (Name: Name(p.Name), Text: Value(root, p.Name) ?? string.Join(", ", List(root, p.Name).Select(Words))))
                .Where(f => f.Text.Length > 0 && !NothingFound.Contains(f.Text))
                .Select(f => f.Text == "yes" ? f.Name : $"{f.Name}: {Words(f.Text)}")];
            if (findings.Count > 0)
            {
                Add($"F{i + 1}", Parts.Assessment, $"{age} findings at triage", string.Join(", ", findings), triage.At, true);
            }

            if (i == 0)
            {
                missing.AddRange(Required.Where(key => Value(root, key) is null && !(key == "heartRate" && Value(root, "noPulse") == "yes")));
            }

            if (!string.IsNullOrWhiteSpace(triage.Remark))
            {
                Add($"R{i + 1}", Parts.Background, "Remark at triage", triage.Remark.Trim(), triage.At, true);
            }
        }

        // A re-triage form starts blank, so each of these comes from the newest triage that has it.
        void AddComplaint(IReadOnlyList<TriageRow> triages)
        {
            var (ticked, typed) = (false, false);
            var allergies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var triage in triages)
            {
                using var inputs = JsonDocument.Parse(triage.Inputs);
                var root = inputs.RootElement;
                var ticks = List(root, "complaints").Concat(List(root, "injuries")).Concat(List(root, "mechanism")).ToList();
                if (!ticked && ticks.Count > 0)
                {
                    ticked = true;
                    Add("C1", Parts.Background, "Ticked at triage", string.Join(", ", ticks.Select(Words)), triage.At);
                }

                if (!typed && Value(root, "otherComplaint") is { } other)
                {
                    typed = true;
                    Add("C2", Parts.Background, "Complaint", other, triage.At, true);
                }

                // Every allergy that anyone wrote: a later form never takes one away.
                if (Value(root, "drugAllergy") is { } allergy && allergies.Add(allergy))
                {
                    Add($"A{allergies.Count}", Parts.Background, "Drug allergy", allergy, triage.At, true);
                }
            }

            if (!ticked && !typed)
            {
                missing.Add("complaint");
            }
        }

        void AddNotes(IReadOnlyList<NoteRow> notes)
        {
            var number = 0;
            foreach (var note in notes)
            {
                using var findings = JsonDocument.Parse(note.Findings);
                foreach (var section in findings.RootElement.ValueKind == JsonValueKind.Object ? findings.RootElement.EnumerateObject().ToList() : [])
                {
                    if ((Value(section.Value, "text") ?? (Value(section.Value, "nad") == "yes" ? "No abnormality detected" : null)) is { } text)
                    {
                        Add($"N{++number}", Parts.Background, $"Doctor's note: {section.Name}", text, note.At, true);
                    }
                }
            }

            if (notes.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n.Diagnosis)) is { } diagnosed)
            {
                Add("D1", Parts.Assessment, "Provisional diagnosis", diagnosed.Diagnosis!.Trim(), diagnosed.At, true);
            }
            else
            {
                missing.Add(notes.Count == 0 ? "doctor_note" : "diagnosis");
            }
        }
    }

    private static string Words(string code) => code.Replace('_', ' ');

    /// <summary>An input's key as words: "burnBsaPercent" is "burn bsa percent".</summary>
    private static string Name(string key) => string.Concat(key.Select(c => char.IsAsciiLetterUpper(c) ? $" {char.ToLowerInvariant(c)}" : c.ToString()));

    /// <summary>What is still open, most urgent first. A state that this code does not know adds nothing and hides nothing.</summary>
    private static List<ToDo> Next(OpenArrival open, ArrivalCard card, DateTimeOffset now)
    {
        var next = new List<ToDo>();
        var dead = open.Decision?.Kind is "died_in_ed" or "brought_dead";
        // Not known counts as urgent, and so does a red of the rules that the nurse did not follow.
        var urgent = open.Zone is null or "red" || open.Alert is not null || open.RulesZones?.Contains("red") == true;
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
            next.Add(new ToDo("doctor", card.ArrivedAt, urgent));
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

        // Also after the decision: a patient who waits for a bed is still here.
        if (!dead && now - card.ArrivedAt >= NearLimit)
        {
            next.Add(new ToDo("near_24h", card.ArrivedAt.AddHours(24), now - card.ArrivedAt >= TimeSpan.FromHours(24)));
        }

        return next;
    }

    /// <summary>
    /// A hash of what was read, without what only the clock changes: the same records give the same value a minute later, and
    /// any new record, patient or item gives another one.
    /// </summary>
    public static string Fingerprint(IEnumerable<PatientSheet> patients, IEnumerable<LeftItem> left)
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
                p.Records,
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
        JsonValueKind.Number => value.TryGetDecimal(out var number) ? number.ToString(CultureInfo.InvariantCulture) : value.GetRawText(),
        JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!.Trim(),
        JsonValueKind.True => "yes",
        _ => null,
    };

    private static IEnumerable<string> List(JsonElement root, string key) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)]
            : [];
}
