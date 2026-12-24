using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>
/// The four read tools of the MCP door (ADR 0044 §9). Each reads what the person's own screen reads, through the same code, at
/// their own hospital, and each patient that is read is audited. Names, phone numbers, tokens and hospital numbers are masked:
/// a patient is known by the arrival id. Nothing here writes a record.
/// </summary>
[McpServerToolType]
internal sealed class HandoverTools(
    RequestSession session, PatientFacts facts, IArrivals arrivals, IProtocolPassages protocol, ITextMasker masker, AuditWriter audit, RequestTransaction transaction)
{
    public const string Board = "board";
    public const string Patient = "patient_records";
    public const string Items = "open_items";
    public const string Protocol = "protocol_search";
    public const int MaxWords = 300;

    public static readonly string[] Names = [Board, Patient, Items, Protocol];

    private const string Refused = "Nurses and doctors of a hospital only.";

    [McpServerTool(Name = Board, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The open patients of the areas: arrival id, age, sex, the zone that a nurse or doctor recorded, complaint and what is still to do.")]
    public Task<string> BoardAsync([Description("all, or one or more of triage_desk, red, yellow, green, with commas. Empty: the areas of the person's device.")] string? areas = null, CancellationToken cancel = default) =>
        ReadAsync(async site =>
        {
            if ((string.IsNullOrWhiteSpace(areas) ? CareAreas.Effective([.. session.DeviceCareAreas]) : CareAreas.Parse(areas)) is not { } filter)
            {
                return "areas is all, or one or more of triage_desk, red, yellow, green.";
            }

            var draft = await facts.ReadAsync(site, filter, cancel);
            var text = new StringBuilder($"{draft.Patients.Count} open patients in {string.Join(", ", filter)}.\n");
            foreach (var p in draft.Patients)
            {
                var known = await IdentifiersAsync(p.ArrivalId, p.DisplayName, p.Token, cancel);
                var complaint = p.Facts.FirstOrDefault(f => f.Id[0] == 'C') is { } c ? Safe(c.Text, known) : "not recorded";
                text.Append($"{p.ArrivalId} | {p.AgeYears} y, {p.Sex} | zone {p.Zone ?? "not recorded"} | {complaint} | to do: {(p.ToDo.Count == 0 ? "nothing" : string.Join(", ", p.ToDo.Select(Due)))}\n");
            }

            await AuditAsync(Board, draft.Patients.Select(p => p.ArrivalId), cancel);
            return text.ToString();
        }, cancel);

    [McpServerTool(Name = Patient, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The records of one open patient: triage, vital signs, doctor's notes, treatments given, and what is not recorded.")]
    public Task<string> PatientAsync([Description("The arrival id from the board tool.")] Guid arrivalId, CancellationToken cancel = default) =>
        ReadAsync(async site =>
        {
            if (await facts.ReadOneAsync(site, arrivalId, cancel) is not { } p)
            {
                return "No open patient with this id.";
            }

            var known = await IdentifiersAsync(p.ArrivalId, p.DisplayName, p.Token, cancel);
            await AuditAsync(Patient, [arrivalId], cancel);
            return string.Join('\n', p.Facts.Select(f => $"{f.Id} | {f.Label}{(f.At is { } at ? $" | {at:u}" : "")} | {Safe(f.Text, known)}")
                .Append("Not recorded: " + (p.Missing.Count == 0 ? "nothing is missing" : string.Join(", ", p.Missing)))
                .Append("To do: " + (p.ToDo.Count == 0 ? "nothing" : string.Join(", ", p.ToDo.Select(Due)))));
        }, cancel);

    [McpServerTool(Name = Items, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The items that people wrote at earlier handovers and nobody has closed, also of patients who have left.")]
    public Task<string> ItemsAsync(CancellationToken cancel = default) =>
        ReadAsync(async site =>
        {
            var draft = await facts.ReadAsync(site, [CareAreas.All], cancel);
            var lines = new List<string>();
            foreach (var p in draft.Patients.Where(p => p.Carried.Count > 0))
            {
                var known = await IdentifiersAsync(p.ArrivalId, p.DisplayName, p.Token, cancel);
                lines.AddRange(p.Carried.Select(i => $"{p.ArrivalId} | since {i.OpenedAt:u} | {Safe(i.Text, known)}"));
            }

            foreach (var i in draft.Left)
            {
                lines.Add($"{i.ArrivalId} | patient has left | since {i.OpenedAt:u} | {Safe(i.Text, await IdentifiersAsync(i.ArrivalId, i.DisplayName, i.Token, cancel))}");
            }

            await AuditAsync(Items, draft.Patients.Where(p => p.Carried.Count > 0).Select(p => p.ArrivalId).Concat(draft.Left.Select(l => l.ArrivalId)), cancel);
            return lines.Count == 0 ? "No open items." : string.Join('\n', lines);
        }, cancel);

    [McpServerTool(Name = Protocol, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Passages of the hospital's triage protocol documents that hold these words. No patient data.")]
    public Task<string> ProtocolAsync([Description("What to look for, up to 300 characters.")] string words, CancellationToken cancel = default) =>
        ReadAsync(async site =>
        {
            if (string.IsNullOrWhiteSpace(words) || words.Length > MaxWords || words.Any(char.IsControl))
            {
                return $"words has 1 to {MaxWords} characters.";
            }

            var found = await protocol.FindAsync(new AiCaller(session.StaffId!.Value, site), words, cancel);
            return found.Count == 0 ? "The protocol documents have no such passage."
                : string.Join("\n\n", found.Select(p => $"{p.Document} > {p.Section}{(p.Sample ? " (sample procedure)" : "")}\n{p.Text}"));
        }, cancel);

    /// <summary>The role check of the API, then the read; the audit rows commit before the answer leaves.</summary>
    private async Task<string> ReadAsync(Func<Guid, Task<string>> read, CancellationToken cancel)
    {
        if (session is not { SiteId: { } site, StaffId: not null, IsCentral: false } || !(session.InRole("Nurse") || session.InRole("Doctor")))
        {
            return Refused;
        }

        var text = await read(site);
        await transaction.CommitAsync(cancel);
        return text;
    }

    private string Safe(string text, KnownIdentifiers known) =>
        LineCheck.TalksToAProgram(text) ? "(not shown: this record holds an instruction to a program; read it in TriageHub)" : masker.Mask(text, known);

    private static string Due(ToDo item) => item.Kind.Replace('_', ' ') + (item.At is { } at ? $" ({at:u}{(item.Late ? ", late" : "")})" : "");

    private async Task<KnownIdentifiers> IdentifiersAsync(Guid arrival, string name, string token, CancellationToken cancel) =>
        KnownPatient.Identifiers(name, token, (await arrivals.ListCardsAsync([arrival], cancel)).Single().IsUnknown, await arrivals.UhidAsync(arrival, cancel));

    private Task AuditAsync(string tool, IEnumerable<Guid> patients, CancellationToken cancel) =>
        audit.WriteAsync([.. patients.Distinct().Select(id => new AuditEntry("record.view", "registration.arrival", id.ToString(), null, null, new JsonObject { ["via"] = "mcp", ["tool"] = tool }))], cancel);
}

/// <summary>What must never reach a model for one patient.</summary>
internal static class KnownPatient
{
    /// <summary>An unknown patient's "name" is words such as "Unknown male": masking those would only spoil the text.</summary>
    public static KnownIdentifiers Identifiers(string name, string token, bool unknown, string? uhid) =>
        new(unknown ? [] : [name], [], uhid is null ? [token] : [uhid, token]);
}
