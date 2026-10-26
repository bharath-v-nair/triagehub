using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Modules.Registration.Internal;

internal sealed record LinkRequest(Guid? PatientId, string? Uhid, NewPatientRequest? NewPatient, ExactLookup? ExactLookup, string? Reason);

internal sealed record UnlinkRequest(string? Reason);

/// <summary>
/// Linking an arrival's patient to a real identity later (ADR 0017 §2). An unknown patient is replaced by a known one: its
/// arrivals move, the link row keeps both patient ids and the arrivals moved, and the whole thing is audited and
/// reversible. A known patient with "UHID pending" gets a UHID that already exists in the directory. TriageHub never issues one.
/// </summary>
internal static class LinkEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/arrivals/{arrivalId:guid}/link-patient", LinkAsync);
        api.MapPost("/arrivals/{arrivalId:guid}/unlink-patient", UnlinkAsync);
    }

    /// <summary>A patient of another site may be attached only by someone holding its exact UHID or full phone.</summary>
    public static async Task<MaskedMatch?> ProveAsync(RequestTransaction transaction, AuditWriter audit, Guid siteId, Guid patientId, ExactLookup? proof, CancellationToken cancel)
    {
        var uhid = Identity.Blank(proof?.Uhid) ? null : proof!.Uhid!.Trim();
        var phone = Identity.Phone10(proof?.Phone);
        return uhid is null && phone is null ? null : (await Identity.AuditedExactAsync(transaction, audit, siteId, uhid, phone, cancel)).FirstOrDefault(m => m.Id == patientId && !m.IsUnknown);
    }

    /// <summary>The arrival's version is its ETag; the client sends it as <c>If-Match</c>.</summary>
    private static IResult? CheckVersion(HttpContext http, Arrival arrival)
    {
        if (!http.Request.Headers.TryGetValue("If-Match", out var header))
        {
            return Problems.Result(StatusCodes.Status428PreconditionRequired, "if_match_required", "If-Match with the arrival version is required");
        }

        return header.ToString().Trim('"') == arrival.Version.ToString() ? null : Problems.Result(StatusCodes.Status409Conflict, "version_conflict", "The arrival changed; reload it");
    }

    private static async Task<IResult> LinkAsync(
        Guid arrivalId, LinkRequest body, HttpContext http, RegistrationDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IPatientDirectory directory, IConfiguration configuration, TimeProvider time, IIdGenerator ids, AuditWriter audit, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(ArrivalEndpoints.FrontRoles))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Not allowed");
        }

        if (await db.Arrivals.FirstOrDefaultAsync(a => a.Id == arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        if (CheckVersion(http, arrival) is { } stale)
        {
            return stale;
        }

        var now = time.GetUtcNow();
        var current = await db.Patients.FirstAsync(p => p.Id == arrival.PatientId, cancel);
        var uhid = Identity.Blank(body.Uhid) ? null : body.Uhid!.Trim();
        if (!current.IsUnknown)
        {
            return await LinkUhidAsync(arrival, current, uhid, body, db, transaction, directory, configuration, now, audit, outbox, cancel);
        }

        Patient? create = null;
        Guid targetId;
        if (body.NewPatient is { } identity)
        {
            if (Identity.Validate(identity, false, Identity.IstDay(now)) is { } invalid)
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "invalid_patient", invalid);
            }

            targetId = body.PatientId ?? ids.NewId();
            create = new Patient
            {
                Id = targetId,
                Uhid = Identity.Blank(identity.Uhid) ? null : identity.Uhid!.Trim(),
                UhidSource = Identity.Blank(identity.Uhid) ? null : "ehealth_search",
                Name = identity.Name!.Trim(),
                Sex = identity.Sex!,
                BirthDate = identity.BirthDate,
                AgeEstimateYears = identity.AgeEstimateYears,
                Phone = Identity.Blank(identity.Phone) ? null : identity.Phone!.Trim(),
                Address = Identity.Blank(identity.Address) ? null : identity.Address!.Trim(),
                CreatedAt = now,
                CreatedBy = author.StaffId,
            };
        }
        else if (body.PatientId is { } chosen)
        {
            var visible = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == chosen, cancel);
            if (visible is null && await ProveAsync(transaction, audit, author.SiteId, chosen, body.ExactLookup, cancel) is null)
            {
                return Problems.Result(StatusCodes.Status422UnprocessableEntity, "patient_not_found", "No patient found; an exact UHID or full phone is needed for a patient of another site");
            }

            if (visible?.IsUnknown == true)
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "target_unknown", "Link to a known patient");
            }

            targetId = chosen;
        }
        else if (uhid is not null)
        {
            var (resolved, failure) = await ResolveUhidAsync(uhid, author.SiteId, transaction, audit, directory, configuration, cancel);
            if (failure is not null)
            {
                return failure;
            }

            targetId = resolved.Id ?? ids.NewId();
            create = resolved.Match is { } match ? FromDirectory(targetId, match, now, author.StaffId) : null;
        }
        else
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "A patient, a new patient or a UHID is required");
        }

        if (targetId == current.Id)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "target_unknown", "Link to a different, known patient");
        }

        if (create is not null)
        {
            db.Patients.Add(create);
        }

        var moved = await db.Arrivals.Where(a => a.PatientId == current.Id).ToListAsync(cancel);
        foreach (var each in moved)
        {
            each.PatientId = targetId;
            each.Version++;
        }

        db.Links.Add(new PatientIdentityLink
        {
            Id = ids.NewId(),
            UnknownPatientId = current.Id,
            KnownPatientId = targetId,
            ArrivalIds = [.. moved.Select(a => a.Id)],
            LinkedBy = author.StaffId,
            LinkedAt = now,
            Reason = body.Reason,
            Signature = author.Signature,
        });
        try
        {
            await db.SaveChangesAsync(cancel);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Problems.Result(StatusCodes.Status409Conflict, "id_in_use", "A patient id or UHID in this request is already in use");
        }

        await audit.WriteAsync([new AuditEntry("patient.identity_linked", "registration.arrival", arrivalId.ToString(), author.SiteId,
            new JsonObject { ["patientId"] = current.Id }, new JsonObject { ["unknownPatientId"] = current.Id, ["knownPatientId"] = targetId, ["arrivals"] = moved.Count })], cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "ArrivalPatientLinked", "arrival", arrivalId.ToString(), new { arrivalId, patientId = targetId }), cancel);
        return TypedResults.Ok(new { arrivalId, patientId = targetId, version = arrival.Version });
    }

    private static async Task<IResult> LinkUhidAsync(
        Arrival arrival, Patient current, string? uhid, LinkRequest body, RegistrationDbContext db, RequestTransaction transaction,
        IPatientDirectory directory, IConfiguration configuration, DateTimeOffset now, AuditWriter audit, Outbox outbox, CancellationToken cancel)
    {
        if (uhid is null || body.PatientId is not null || body.NewPatient is not null)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "not_unknown", "Only an unknown patient is linked to another patient; a known patient can be given a UHID");
        }

        if (current.Uhid is not null)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "uhid_set", "This patient already has a UHID");
        }

        var (resolved, failure) = await ResolveUhidAsync(uhid, arrival.SiteId, transaction, audit, directory, configuration, cancel);
        if (failure is not null)
        {
            return failure;
        }

        if (resolved.Id is not null)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "uhid_in_use", "Another patient already has this UHID");
        }

        current.Uhid = resolved.Match!.Uhid;
        current.UhidSource = "linked_later";
        current.LinkedAt = now;
        arrival.Version++;
        await db.SaveChangesAsync(cancel);
        await audit.WriteAsync([new AuditEntry("patient.uhid_linked", "registration.patient", current.Id.ToString(), arrival.SiteId, null, new JsonObject { ["arrivalId"] = arrival.Id })], cancel);
        await outbox.EnqueueAsync(new OutboxEvent(arrival.SiteId, "ArrivalPatientLinked", "arrival", arrival.Id.ToString(), new { arrivalId = arrival.Id, patientId = current.Id }), cancel);
        return TypedResults.Ok(new { arrivalId = arrival.Id, patientId = current.Id, version = arrival.Version });
    }

    /// <summary>A UHID that already belongs to a local patient (Id), or one found in the directory (Match); never a made-up one.</summary>
    private static async Task<((Guid? Id, DirectoryPatient? Match), IResult?)> ResolveUhidAsync(
        string uhid, Guid siteId, RequestTransaction transaction, AuditWriter audit, IPatientDirectory directory, IConfiguration configuration, CancellationToken cancel)
    {
        if ((await Identity.AuditedExactAsync(transaction, audit, siteId, uhid, null, cancel)).FirstOrDefault() is { } local)
        {
            return ((local.Id, null), null);
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(configuration.GetValue("Directory:TimeoutMs", 2000));
            var match = (await directory.SearchAsync(uhid, timeout.Token)).FirstOrDefault(m => m.Uhid.Equals(uhid, StringComparison.OrdinalIgnoreCase));
            return match is null
                ? (default, Problems.Result(StatusCodes.Status404NotFound, "uhid_not_found", "No patient has this UHID; TriageHub does not issue UHIDs"))
                : ((null, match), null);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return (default, Problems.Result(StatusCodes.Status503ServiceUnavailable, "directory_unavailable", "The patient directory did not answer; try again"));
        }
    }

    private static Patient FromDirectory(Guid id, DirectoryPatient match, DateTimeOffset now, Guid author) => new()
    {
        Id = id,
        Uhid = match.Uhid,
        UhidSource = "ehealth_search",
        Name = match.Name,
        Sex = match.Sex,
        AgeEstimateYears = match.AgeYears,
        Phone = match.Phone,
        CreatedAt = now,
        CreatedBy = author,
    };

    private static async Task<IResult> UnlinkAsync(
        Guid arrivalId, UnlinkRequest body, HttpContext http, RegistrationDbContext db, ICommandAuthor authors, TimeProvider time, AuditWriter audit, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(ArrivalEndpoints.FrontRoles))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Not allowed");
        }

        if (await db.Arrivals.FirstOrDefaultAsync(a => a.Id == arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        if (Identity.Blank(body.Reason))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "reason_required", "A reason is required to reverse a link");
        }

        if (CheckVersion(http, arrival) is { } stale)
        {
            return stale;
        }

        var link = await db.Links.Where(l => l.ReversedAt == null && l.ArrivalIds.Contains(arrivalId)).OrderByDescending(l => l.LinkedAt).FirstOrDefaultAsync(cancel);
        if (link is null)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "not_linked", "This arrival has no link to reverse");
        }

        var moved = await db.Arrivals.Where(a => link.ArrivalIds.Contains(a.Id) && a.PatientId == link.KnownPatientId).ToListAsync(cancel);
        foreach (var each in moved)
        {
            each.PatientId = link.UnknownPatientId;
            each.Version++;
        }

        link.ReversedAt = time.GetUtcNow();
        link.ReversedBy = author.StaffId;
        link.ReverseReason = body.Reason!.Trim();
        await db.SaveChangesAsync(cancel);
        await audit.WriteAsync([new AuditEntry("patient.identity_unlinked", "registration.arrival", arrivalId.ToString(), author.SiteId,
            new JsonObject { ["patientId"] = link.KnownPatientId }, new JsonObject { ["unknownPatientId"] = link.UnknownPatientId, ["knownPatientId"] = link.KnownPatientId, ["arrivals"] = moved.Count })], cancel);
        return TypedResults.Ok(new { arrivalId, patientId = link.UnknownPatientId, version = arrival.Version });
    }
}
