using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

internal sealed record RecordAssessmentRequest(
    DateTimeOffset? PerformedAt, string? Kind, JsonElement? Findings, string? ProvisionalDiagnosis, Guid? SupersedesId, string? AmendReason);

internal sealed record RecordTreatmentRequest(string? What, string? DoseRoute, DateTimeOffset? GivenAt, Guid? GivenBy, string? Reason);

/// <summary>
/// The doctor's ED record (ADR 0017, LLD §4.8): assessments and treatment entries. Medico-legal records: append-only (the
/// runtime roles have no update or delete grant), a correction is a new row with a reason pointing at the original, every
/// row carries its author from <see cref="ICommandAuthor"/> and is audited. Never rejected for content (ADR 0015 B6): a
/// missing reason is stored with a flag. Nothing here changes a triage zone.
/// </summary>
internal static class DoctorEndpoints
{
    internal static readonly string[] Doctor = ["Doctor"];
    private static readonly string[] Readers = ["Nurse", "Doctor"];

    private static readonly Dictionary<string, string[]> Sections = new()
    {
        ["trauma"] = ["a", "b", "c", "d", "e"],
        ["medical"] = ["rs", "cvs", "cns", "pa", "local"],
    };

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/arrivals/{arrivalId:guid}/assessments", AssessAsync);
        api.MapGet("/arrivals/{arrivalId:guid}/assessments", AssessmentsAsync);
        api.MapPost("/arrivals/{arrivalId:guid}/treatments", (Guid arrivalId, RecordTreatmentRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction,
            ICommandAuthor authors, IArrivals arrivals, IStaffDirectory staff, TimeProvider time, IIdGenerator ids, Outbox outbox, CancellationToken cancel) =>
            TreatAsync(arrivalId, null, body, http, db, transaction, authors, arrivals, staff, time, ids, outbox, cancel));
        api.MapPost("/arrivals/{arrivalId:guid}/treatments/{entryId:guid}/amendments", (Guid arrivalId, Guid entryId, RecordTreatmentRequest body, HttpContext http,
            TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors, IArrivals arrivals, IStaffDirectory staff, TimeProvider time, IIdGenerator ids,
            Outbox outbox, CancellationToken cancel) => TreatAsync(arrivalId, entryId, body, http, db, transaction, authors, arrivals, staff, time, ids, outbox, cancel));
        api.MapGet("/arrivals/{arrivalId:guid}/treatments", TreatmentsAsync);
        MlcEndpoints.Map(api);
        PreviousVisitEndpoints.Map(api);
    }

    private static async Task<IResult> AssessAsync(
        Guid arrivalId, RecordAssessmentRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, TimeProvider time, IIdGenerator ids, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Doctor))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a doctor records an assessment");
        }

        if (body is not { PerformedAt: { } performedAt, Kind: { } kind } || !Sections.TryGetValue(kind, out var sections)
            || Findings(body.Findings, sections) is not { } findings)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "performedAt, kind and findings of that kind ({text, nad}) are required");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var now = time.GetUtcNow();
        var flags = new List<string>();
        var at = ClinicalTime.Resolve(performedAt, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);
        if (body.SupersedesId is { } supersedes)
        {
            if (!await db.Assessments.AnyAsync(a => a.Id == supersedes && a.ArrivalId == arrivalId, cancel))
            {
                flags.Add("supersedes_unknown");
            }

            if (string.IsNullOrWhiteSpace(body.AmendReason))
            {
                flags.Add("amend_reason_missing");
            }
        }
        else if (!string.IsNullOrWhiteSpace(body.AmendReason))
        {
            // A correction whose original was not named: kept with its reason and flagged, so a reviewer can link it (ADR 0015 B6).
            flags.Add("supersedes_missing");
        }

        await TouchAsync(db, arrival, at, flags, cancel, author.StaffId);
        var assessment = new DoctorAssessment
        {
            Id = ids.NewId(),
            ArrivalId = arrivalId,
            SiteId = author.SiteId,
            Kind = kind,
            Findings = findings.ToJsonString(),
            ProvisionalDiagnosis = body.ProvisionalDiagnosis,
            PerformedAt = at,
            ReceivedAt = now,
            DoctorId = author.StaffId,
            SupersedesId = body.SupersedesId,
            AmendReason = body.AmendReason,
            ValidationFlags = [.. flags],
            Signature = author.Signature,
        };
        db.Assessments.Add(assessment);
        await db.SaveChangesAsync(cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "AssessmentRecorded", "arrival", arrivalId.ToString(),
            new { arrivalId, assessmentId = assessment.Id, supersedesId = assessment.SupersedesId }), cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/assessments", Assessment(assessment, superseded: false));
    }

    private static async Task<IResult> AssessmentsAsync(
        Guid arrivalId, HttpContext http, TriageDbContext db, ICommandAuthor authors, IArrivals arrivals, AuditWriter audit, CancellationToken cancel)
    {
        if (await ReadableAsync(arrivalId, http, authors, arrivals, cancel) is { } refused)
        {
            return refused;
        }

        var items = await db.Assessments.AsNoTracking().Where(a => a.ArrivalId == arrivalId).OrderByDescending(a => a.PerformedAt).ThenByDescending(a => a.Id).ToListAsync(cancel);
        var superseded = items.Where(a => a.SupersedesId is not null).Select(a => a.SupersedesId!.Value).ToHashSet();
        await ViewedAsync(audit, "triage.doctor_assessment", arrivalId, items.Count, cancel);
        return TypedResults.Ok(new { items = items.Select(a => Assessment(a, superseded.Contains(a.Id))) });
    }

    /// <summary>A treatment entry, or an amendment of <paramref name="amends"/> (same arrival) with a reason; the original is never touched.</summary>
    private static async Task<IResult> TreatAsync(
        Guid arrivalId, Guid? amends, RecordTreatmentRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, IStaffDirectory staff, TimeProvider time, IIdGenerator ids, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Doctor))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a doctor records treatment");
        }

        if (body is not { GivenAt: { } givenAt, GivenBy: { } givenBy } || string.IsNullOrWhiteSpace(body.What))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "what, givenAt and givenBy are required");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival
            || (amends is { } original && !await db.Treatments.AnyAsync(t => t.Id == original && t.ArrivalId == arrivalId, cancel)))
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", amends is null ? "Arrival not found" : "Treatment entry not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var now = time.GetUtcNow();
        var flags = new List<string>();
        var at = ClinicalTime.Resolve(givenAt, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);
        if (amends is not null && string.IsNullOrWhiteSpace(body.Reason))
        {
            flags.Add("amend_reason_missing");
        }

        if (!await staff.HoldsRoleAtSiteAsync(givenBy, author.SiteId, cancel))
        {
            flags.Add("given_by_unknown");
        }

        await TouchAsync(db, arrival, at, flags, cancel);
        var entry = new TreatmentEntry
        {
            Id = ids.NewId(),
            ArrivalId = arrivalId,
            SiteId = author.SiteId,
            What = body.What.Trim(),
            DoseRoute = body.DoseRoute,
            GivenAt = at,
            GivenBy = givenBy,
            RecordedBy = author.StaffId,
            RecordedAt = now,
            AmendsId = amends,
            AmendReason = amends is null ? null : body.Reason,
            ValidationFlags = [.. flags],
            Signature = author.Signature,
        };
        db.Treatments.Add(entry);
        await db.SaveChangesAsync(cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "TreatmentRecorded", "arrival", arrivalId.ToString(),
            new { arrivalId, entryId = entry.Id, amendsId = entry.AmendsId }), cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/treatments", Treatment(entry, []));
    }

    private static async Task<IResult> TreatmentsAsync(
        Guid arrivalId, HttpContext http, TriageDbContext db, ICommandAuthor authors, IArrivals arrivals, AuditWriter audit, CancellationToken cancel)
    {
        if (await ReadableAsync(arrivalId, http, authors, arrivals, cancel) is { } refused)
        {
            return refused;
        }

        var items = await db.Treatments.AsNoTracking().Where(t => t.ArrivalId == arrivalId).OrderBy(t => t.GivenAt).ThenBy(t => t.Id).ToListAsync(cancel);
        var amendedBy = items.Where(t => t.AmendsId is not null).ToLookup(t => t.AmendsId!.Value, t => t.Id);
        await ViewedAsync(audit, "triage.treatment_entry", arrivalId, items.Count, cancel);
        return TypedResults.Ok(new { items = items.Select(t => Treatment(t, [.. amendedBy[t.Id]])) });
    }

    /// <summary>
    /// The earliest assessment or treatment entry is first doctor contact (LLD §4.4) when it is earlier than the one recorded; a note after the
    /// disposition is kept and flagged. An assessment's author becomes the responsible doctor when none is named yet. The status and the zone are
    /// left alone (LLD §4.3).
    /// </summary>
    private static async Task TouchAsync(TriageDbContext db, ArrivalRef arrival, DateTimeOffset at, List<string> flags, CancellationToken cancel, Guid? assessedBy = null)
    {
        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        if (state.Status == "closed")
        {
            flags.Add("after_disposition");
            return;
        }

        state.FirstDoctorAt = state.FirstDoctorAt is { } first && first <= at ? first : at;
        LwbsEndpoints.Present(state, at); // a doctor's note proves the patient was here (ADR 0026 §4)
        state.ResponsibleDoctorId ??= assessedBy; // no "seen" yet: the assessing doctor has taken the arrival (ADR 0020 §3)
    }

    /// <summary>Clinical staff of the arrival's site (RLS hides another site's arrival: 404).</summary>
    internal static async Task<IResult?> ReadableAsync(Guid arrivalId, HttpContext http, ICommandAuthor authors, IArrivals arrivals, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Readers))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Clinical staff only");
        }

        return await arrivals.FindAsync(arrivalId, cancel) is null ? Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found") : null;
    }

    /// <summary>A record view of clinical notes (ADR 0011), by arrival; the notes themselves never go in the audit row.</summary>
    internal static Task ViewedAsync(AuditWriter audit, string entity, Guid arrivalId, int count, CancellationToken cancel) =>
        audit.WriteAsync([new AuditEntry("record.view", entity, arrivalId.ToString(), null, null, new JsonObject { ["rows"] = count })], cancel);

    /// <summary>The newest assessment no other one supersedes: the one the view and the eHealth summary show.</summary>
    internal static DoctorAssessment? Latest(IReadOnlyCollection<DoctorAssessment> assessments)
    {
        var superseded = assessments.Where(a => a.SupersedesId is not null).Select(a => a.SupersedesId!.Value).ToHashSet();
        return assessments.Where(a => !superseded.Contains(a.Id)).OrderByDescending(a => a.PerformedAt).ThenByDescending(a => a.Id).FirstOrDefault();
    }

    /// <summary>The kind's sections as <c>{text, nad}</c>; null when a key is not the kind's or a value is not a finding (a malformed request).</summary>
    private static JsonObject? Findings(JsonElement? findings, string[] sections)
    {
        if (findings is not { ValueKind: JsonValueKind.Object } value)
        {
            return null;
        }

        var result = new JsonObject();
        foreach (var property in value.EnumerateObject())
        {
            if (!sections.Contains(property.Name) || property.Value.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var text = property.Value.TryGetProperty("text", out var t) ? t : default;
            var nad = property.Value.TryGetProperty("nad", out var n) ? n : default;
            if (text.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String)
                || nad.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }

            result[property.Name] = new JsonObject { ["text"] = text.ValueKind == JsonValueKind.String ? text.GetString() : null, ["nad"] = nad.ValueKind == JsonValueKind.True };
        }

        return result;
    }

    internal static object Assessment(DoctorAssessment a, bool superseded) => new
    {
        assessmentId = a.Id,
        a.Kind,
        findings = JsonNode.Parse(a.Findings),
        a.ProvisionalDiagnosis,
        a.PerformedAt,
        a.ReceivedAt,
        a.DoctorId,
        a.SupersedesId,
        a.AmendReason,
        a.ValidationFlags,
        superseded,
    };

    internal static object Treatment(TreatmentEntry t, Guid[] amendedBy) => new
    {
        entryId = t.Id,
        t.What,
        t.DoseRoute,
        t.GivenAt,
        t.GivenBy,
        t.RecordedBy,
        t.RecordedAt,
        t.AmendsId,
        t.AmendReason,
        t.ValidationFlags,
        amendedBy,
    };
}
