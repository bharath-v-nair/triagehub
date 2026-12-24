using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>The shift handover's API (ADR 0044), for the nurses and doctors of a site: read the draft, approve it, open the last one.</summary>
internal static class HandoverEndpoints
{
    public const int MaxNote = 500;
    public const int MaxItem = 200;
    public const int MaxNewItems = 10;

    /// <summary>A draft older than a shift is made again, not approved.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

    public static void Map(IEndpointRouteBuilder api)
    {
        var handover = api.MapGroup("/handover");
        handover.MapGet("/draft", DraftAsync);
        handover.MapPost("/approve", ApproveAsync);
        handover.MapGet("/latest", LatestAsync);
        handover.MapPost("/patients/{arrivalId:guid}/lines", LinesAsync).AllowWithoutIdempotencyKey(); // stores nothing: asking twice asks twice
    }

    private static async Task<IResult> DraftAsync(string? areas, HttpContext http, ICommandAuthor authors, RequestSession session, PatientFacts facts,
        AuditWriter audit, TimeProvider time, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (Filter(areas, session) is not { } filter)
        {
            return InvalidAreas();
        }

        var draft = await facts.ReadAsync(author.SiteId, filter, cancel);
        // The sheet shows each patient's record, so each one counts as opened.
        await audit.WriteAsync(Views(draft.Patients.Select(p => p.ArrivalId).Concat(draft.Left.Select(l => l.ArrivalId))), cancel);
        return TypedResults.Ok(new { areas = filter, preparedAt = time.GetUtcNow(), draft.Fingerprint, draft.Patients, draft.Left });
    }

    /// <summary>Lines from this patient's notes (ADR 0044 §2). Every outcome is a 200: without lines the sheet is still complete.</summary>
    private static async Task<IResult> LinesAsync(Guid arrivalId, HttpContext http, ICommandAuthor authors, PatientFacts facts, HandoverLines lines, IArrivals arrivals,
        AuditWriter audit, RequestTransaction transaction, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (await facts.ReadOneAsync(author.SiteId, arrivalId, cancel) is not { } patient)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No open patient with this id");
        }

        await audit.WriteAsync(Views([arrivalId]), cancel);
        // An unknown patient's "name" is words such as "Unknown male": masking those would only spoil the text.
        var unknown = (await arrivals.ListCardsAsync([arrivalId], cancel)).Single().IsUnknown;
        var identifiers = new KnownIdentifiers(unknown ? [] : [patient.DisplayName], [], await arrivals.UhidAsync(arrivalId, cancel) is { } uhid ? [uhid, patient.Token] : [patient.Token]);
        // The records are read and the opening is audited. The agent may take most of a minute, and holds no connection.
        await transaction.CommitAndReleaseAsync(cancel);
        return TypedResults.Ok(await lines.WriteAsync(patient.Facts, identifiers, new AiCaller(author.StaffId, author.SiteId), cancel));
    }

    private static async Task<IResult> ApproveAsync(ApproveBody body, HttpContext http, ICommandAuthor authors, PatientFacts facts, HandoverStore store,
        IStaffDirectory staff, TimeProvider time, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (CareAreas.Parse(body.Areas ?? "") is not { } areas || body.Fingerprint is not { Length: > 0 } || body.PreparedAt is not { } preparedAt || preparedAt > time.GetUtcNow().AddMinutes(1) || preparedAt < time.GetUtcNow() - MaxAge)
        {
            return Invalid("areas, fingerprint and preparedAt come from the draft");
        }

        var entries = body.Patients ?? [];
        if (entries.Any(e => e is null))
        {
            return Invalid("A patient is empty");
        }

        if (entries.Select(e => e.ArrivalId).Distinct().Count() != entries.Count)
        {
            return Invalid("A patient is in the list twice");
        }

        if (entries.Any(e => e.Note?.Trim().Length > MaxNote || e.NewItems?.Count > MaxNewItems || e.NewItems?.Any(i => i?.Trim().Length > MaxItem) == true))
        {
            return Invalid($"A note has at most {MaxNote} characters, an item {MaxItem}, and a patient {MaxNewItems} new items");
        }

        if (entries.SelectMany(e => (e.NewItems ?? []).Append(e.Note).Concat((e.Lines ?? []).Select(l => l?.Edited))).Any(t => t?.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) == true))
        {
            return Invalid("A note or an item has a character that cannot be stored");
        }

        await store.LockAsync(author.SiteId, cancel);
        var draft = await facts.ReadAsync(author.SiteId, areas, cancel);
        if (draft.Fingerprint != body.Fingerprint)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "records_changed", "A record changed after this sheet was made. Look at it again, then approve.");
        }

        // Only a patient of this sheet, and only an item that this sheet shows for that patient.
        var carried = draft.Patients.ToDictionary(p => p.ArrivalId, p => p.Carried.Select(c => c.Id).ToHashSet());
        var closed = entries.SelectMany(e => e.ClosedItems ?? []).Concat(body.ClosedLeft ?? []).ToList();
        if (entries.Any(e => !carried.TryGetValue(e.ArrivalId, out var own) || (e.ClosedItems ?? []).Any(i => !own.Contains(i)))
            || (body.ClosedLeft ?? []).Except(draft.Left.Select(l => l.Id)).Any() || closed.Distinct().Count() != closed.Count)
        {
            return Invalid("A patient or an item is not on this sheet");
        }

        // The browser sends a line back, so the server checks it again, against the records as they are now.
        var shown = draft.Patients.ToDictionary(p => p.ArrivalId, p => p.Facts);
        if (entries.Any(e => e.Lines?.Count > LineCheck.MaxLines || (e.Lines ?? []).Any(l => l is null || l.Edited?.Trim().Length > LineCheck.MaxText || LineCheck.Check(l, shown[e.ArrivalId]).Text is null)))
        {
            return Invalid("A line does not stand in the records of its patient");
        }

        // Stored as the record says it, not as the browser sent it.
        entries = [.. entries.Select(e => e with { Lines = [.. (e.Lines ?? []).Select(l => l with { Quote = LineCheck.Check(l, shown[e.ArrivalId]).Text })] })];

        var approver = (await staff.DisplayNamesAsync(author.SiteId, [author.StaffId], cancel)).GetValueOrDefault(author.StaffId, "");
        var id = await store.SaveAsync(author, approver, areas, preparedAt, draft, body with { Patients = entries }, cancel);
        return TypedResults.Created("/api/v1/handover/latest", new { id });
    }

    /// <summary>
    /// The last approved sheet of each area, with the names as they are now. Two areas can have two sheets, and an area with
    /// none is named, so nobody takes the sheet of one area for the whole department.
    /// </summary>
    private static async Task<IResult> LatestAsync(string? areas, HttpContext http, ICommandAuthor authors, RequestSession session, HandoverStore store, IArrivals arrivals, AuditWriter audit, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (Filter(areas, session) is not { } filter)
        {
            return InvalidAreas();
        }

        string[] wanted = filter.Contains(CareAreas.All) ? CareAreas.Areas : [.. filter.Distinct()];
        var found = await store.LatestAsync(author.SiteId, wanted, cancel);
        if (found.Count == 0)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No handover has been approved yet");
        }

        var sheets = found.Select(f => f.Sheet).DistinctBy(s => s.Id).OrderByDescending(s => s.ApprovedAt).Select(s => (Row: s, Content: JsonNode.Parse(s.Content)!)).ToList();
        var people = sheets.SelectMany(s => s.Content["patients"]!.AsArray().Concat(s.Content["left"]!.AsArray())).ToList();
        Guid[] ids = [.. people.Select(p => p!["arrivalId"]!.GetValue<Guid>()).Distinct()];
        var names = (await arrivals.ListCardsAsync(ids, cancel)).ToDictionary(c => c.Id, c => c.DisplayName);
        foreach (var person in people)
        {
            person!["displayName"] = names.GetValueOrDefault(person["arrivalId"]!.GetValue<Guid>(), "");
        }

        await audit.WriteAsync(Views(ids), cancel);
        return TypedResults.Ok(new
        {
            sheets = sheets.Select(s => new { s.Row.Id, s.Row.Areas, s.Row.ApprovedAt, s.Row.ApproverName, s.Content }),
            uncovered = wanted.Except(found.Select(f => f.Area)),
        });
    }

    private static AuditEntry[] Views(IEnumerable<Guid> arrivals) =>
        [.. arrivals.Distinct().Select(id => new AuditEntry("record.view", "registration.arrival", id.ToString(), null, null, new JsonObject { ["via"] = "handover" }))];

    private static CommandAuthor? Author(HttpContext http, ICommandAuthor authors) =>
        authors.Resolve(http) is { } author && author.InRole("Nurse", "Doctor") ? author : null;

    /// <summary>The areas as asked, else the device's own; null when one is not an area.</summary>
    private static string[]? Filter(string? areas, RequestSession session) => areas is null ? CareAreas.Effective([.. session.DeviceCareAreas]) : CareAreas.Parse(areas);

    private static IResult InvalidAreas() => Invalid("areas is all, or one or more of triage_desk, red, yellow, green");

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Nurses and doctors only");

    private static IResult Invalid(string text) => Problems.Result(StatusCodes.Status400BadRequest, "invalid_handover", text);
}
