using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>The shift handover's API (ADR 0044), for the nurses and doctors of a site: read the draft, approve it, open the last one.</summary>
internal static class HandoverEndpoints
{
    public const int MaxNote = 500;
    public const int MaxItem = 200;
    public const int MaxNewItems = 10;

    public static void Map(IEndpointRouteBuilder api)
    {
        var handover = api.MapGroup("/handover");
        handover.MapGet("/draft", DraftAsync);
        handover.MapPost("/approve", ApproveAsync);
        handover.MapGet("/latest", LatestAsync);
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
        await audit.WriteAsync([.. draft.Patients.Select(p =>
            new AuditEntry("record.view", "registration.arrival", p.ArrivalId.ToString(), null, null, new JsonObject { ["via"] = "handover" }))], cancel);
        return TypedResults.Ok(new { areas = filter, preparedAt = time.GetUtcNow(), draft.Fingerprint, draft.Patients, draft.Left });
    }

    private static async Task<IResult> ApproveAsync(ApproveBody body, HttpContext http, ICommandAuthor authors, PatientFacts facts, HandoverStore store,
        IStaffDirectory staff, TimeProvider time, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (CareAreas.Parse(body.Areas ?? "") is not { } areas || body.Fingerprint is not { Length: > 0 } || body.PreparedAt is not { } preparedAt || preparedAt > time.GetUtcNow().AddMinutes(1))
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

        var approver = (await staff.DisplayNamesAsync(author.SiteId, [author.StaffId], cancel)).GetValueOrDefault(author.StaffId, "");
        var id = await store.SaveAsync(author, approver, areas, preparedAt, draft, body, cancel);
        return TypedResults.Created("/api/v1/handover/latest", new { id });
    }

    /// <summary>The last approved sheet that covers the areas, with the names as they are now. For all areas: the last one of any area.</summary>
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

        if (await store.LatestAsync(author.SiteId, filter, cancel) is not { } sheet)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No handover has been approved yet");
        }

        var content = JsonNode.Parse(sheet.Content)!;
        var patients = content["patients"]!.AsArray();
        Guid[] ids = [.. patients.Select(p => p!["arrivalId"]!.GetValue<Guid>())];
        var names = (await arrivals.ListCardsAsync(ids, cancel)).ToDictionary(c => c.Id, c => c.DisplayName);
        foreach (var patient in patients)
        {
            patient!["displayName"] = names.GetValueOrDefault(patient["arrivalId"]!.GetValue<Guid>(), "");
        }

        await audit.WriteAsync([.. ids.Select(id => new AuditEntry("record.view", "registration.arrival", id.ToString(), null, null, new JsonObject { ["via"] = "handover" }))], cancel);
        return TypedResults.Ok(new { sheet.Id, sheet.Areas, sheet.ApprovedAt, sheet.ApproverName, content });
    }

    private static CommandAuthor? Author(HttpContext http, ICommandAuthor authors) =>
        authors.Resolve(http) is { } author && author.InRole("Nurse", "Doctor") ? author : null;

    /// <summary>The areas as asked, else the device's own; null when one is not an area.</summary>
    private static string[]? Filter(string? areas, RequestSession session) => areas is null ? CareAreas.Effective([.. session.DeviceCareAreas]) : CareAreas.Parse(areas);

    private static IResult InvalidAreas() => Invalid("areas is all, or one or more of triage_desk, red, yellow, green");

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Nurses and doctors only");

    private static IResult Invalid(string text) => Problems.Result(StatusCodes.Status400BadRequest, "invalid_handover", text);
}
