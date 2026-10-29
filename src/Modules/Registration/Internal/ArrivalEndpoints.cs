using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Registration.Internal;

internal sealed record RegisterRequest(
    Guid ArrivalId, Guid? PatientId, NewPatientRequest? NewPatient, bool IsUnknown, string? ModeOfArrival, string? Token,
    bool BroughtDeadAwaitingDoctor, string? PhoneSkipReason, string? AddressSkipReason, bool PossibleMlc, ExactLookup? ExactLookup, DateTimeOffset? ArrivedAt,
    string? BroughtByName, string? BroughtByRelation, string? GuardianName, string? GuardianRelation);

/// <summary>Registering an arrival and issuing a token (ADR 0015 B4; ADR 0017 §2).</summary>
internal static partial class ArrivalEndpoints
{
    private static readonly string[] DeskRoles = ["DEO", "Nurse"];
    internal static readonly string[] FrontRoles = ["DEO", "Nurse", "Doctor"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/arrivals", RegisterAsync);
        api.MapGet("/arrivals/{arrivalId:guid}/slip", SlipAsync);
        LinkEndpoints.Map(api);
        SearchEndpoint.Map(api);
    }

    /// <summary>
    /// One transaction: patient (if new), arrival, token, audit rows (the audit interceptor) and the outbox event. A resend
    /// with the same <c>Idempotency-Key</c> is answered by the stored response; a resend with a new key but the same
    /// client <c>arrivalId</c> finds the arrival and returns it, so a retry never makes a second patient or arrival.
    /// </summary>
    private static async Task<IResult> RegisterAsync(
        RegisterRequest body, HttpContext http, RegistrationDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        TimeProvider time, IIdGenerator ids, Outbox outbox, AuditWriter audit, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(DeskRoles))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only the data entry operator and the nurse register arrivals");
        }

        var now = time.GetUtcNow();
        var today = Identity.IstDay(now);
        if (await db.Arrivals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == body.ArrivalId, cancel) is { } existing)
        {
            var known = await db.Patients.AsNoTracking().FirstAsync(p => p.Id == existing.PatientId, cancel);
            return TypedResults.Ok(Response(existing, Identity.Label(known, today)));
        }

        if (body.ArrivalId == Guid.Empty || body.ModeOfArrival is null || !Identity.Modes.Contains(body.ModeOfArrival)
            || (body.Token is not null && !TokenShape().IsMatch(body.Token))
            || (body.PhoneSkipReason is not null && !Identity.SkipReasons.Contains(body.PhoneSkipReason))
            || (body.AddressSkipReason is not null && !Identity.SkipReasons.Contains(body.AddressSkipReason)))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Mode of arrival, token or skip reason not accepted");
        }

        var flags = new List<string>();
        Patient? create = null;
        Guid patientId;
        bool hasPhone, hasAddress;
        string label;
        if (body.NewPatient is { } identity)
        {
            if (Identity.Validate(identity, body.IsUnknown, today) is { } invalid)
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "invalid_patient", invalid);
            }

            // A UHID that already belongs to a patient is linked to that patient and flagged, never rejected (ADR 0015 B4).
            var clash = Identity.Blank(identity.Uhid) ? [] : await Identity.AuditedExactAsync(transaction, audit, author.SiteId, identity.Uhid!.Trim(), null, cancel);
            if (clash.Count > 0)
            {
                (patientId, hasPhone, hasAddress, label) = (clash[0].Id, clash[0].HasPhone, clash[0].HasAddress, clash[0].Initials);
                flags.Add("uhid_clash");
            }
            else if (body.PatientId is { } chosen && await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == chosen, cancel) is { } found)
            {
                (patientId, hasPhone, hasAddress, label) = (found.Id, !Identity.Blank(found.Phone), !Identity.Blank(found.Address), Identity.Label(found, today));
            }
            else
            {
                patientId = body.PatientId ?? ids.NewId();
                create = NewPatient(patientId, identity, body.IsUnknown, now, author.StaffId);
                (hasPhone, hasAddress, label) = (!Identity.Blank(identity.Phone), !Identity.Blank(identity.Address), Identity.Label(create, today));
            }
        }
        else if (body.PatientId is { } existingId)
        {
            if (await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == existingId, cancel) is { } visible)
            {
                (patientId, hasPhone, hasAddress, label) = (visible.Id, !Identity.Blank(visible.Phone), !Identity.Blank(visible.Address), Identity.Label(visible, today));
            }
            else if (await LinkEndpoints.ProveAsync(transaction, audit, author.SiteId, existingId, body.ExactLookup, cancel) is { } proven)
            {
                (patientId, hasPhone, hasAddress, label) = (proven.Id, proven.HasPhone, proven.HasAddress, proven.Initials);
            }
            else
            {
                return Problems.Result(StatusCodes.Status422UnprocessableEntity, "patient_not_found", "No patient found; an exact UHID or full phone is needed for a patient of another site");
            }
        }
        else
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_patient", "A patient or a new patient is required");
        }

        // A blank phone or address needs a reason. An offline tablet's registration (it carries its own token) is kept and flagged instead (ADR 0015 B6).
        string? phoneReason = null, addressReason = null;
        foreach (var (present, reason, name) in new[] { (hasPhone, body.PhoneSkipReason, "phone"), (hasAddress, body.AddressSkipReason, "address") })
        {
            var kept = present ? null : reason;
            if (!present && kept is null)
            {
                if (body.Token is null)
                {
                    return Problems.Result(StatusCodes.Status400BadRequest, "skip_reason_required", $"A reason is required when the {name} is left blank");
                }

                flags.Add($"{name}_skip_reason_missing");
            }

            if (name == "phone")
            {
                phoneReason = kept;
            }
            else
            {
                addressReason = kept;
            }
        }

        var token = body.Token ?? await NextTokenAsync(transaction, author.SiteId, today, cancel);
        if (body.Token is not null && await db.Arrivals.AnyAsync(a => a.TokenDay == today && a.Token == token, cancel))
        {
            return Problems.Result(StatusCodes.Status409Conflict, "token_in_use", "This token was already used today at this site");
        }

        var arrivedAt = body.ArrivedAt is { } reported && reported <= now.AddMinutes(2) ? reported : now;
        var arrival = new Arrival
        {
            Id = body.ArrivalId,
            SiteId = author.SiteId,
            PatientId = patientId,
            Token = token,
            TokenDay = today,
            ArrivedAt = arrivedAt,
            ReceivedAt = now,
            ModeOfArrival = body.ModeOfArrival,
            BroughtDeadFlag = body.BroughtDeadAwaitingDoctor,
            PhoneSkipReason = phoneReason,
            AddressSkipReason = addressReason,
            BroughtByName = body.BroughtByName,
            BroughtByRelation = body.BroughtByRelation,
            GuardianName = body.GuardianName,
            GuardianRelation = body.GuardianRelation,
            ValidationFlags = [.. flags],
            Version = 1,
            CreatedAt = now,
            CreatedBy = author.StaffId,
        };
        if (create is not null)
        {
            db.Patients.Add(create);
        }

        db.Arrivals.Add(arrival);
        try
        {
            await db.SaveChangesAsync(cancel);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique)
        {
            // The request transaction is aborted; the pipeline ends it without committing anything.
            return Problems.Result(StatusCodes.Status409Conflict, unique.ConstraintName?.Contains("token", StringComparison.Ordinal) == true ? "token_in_use" : "id_in_use",
                "An id, token or UHID in this request is already in use");
        }

        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "ArrivalRegistered", "arrival", arrival.Id.ToString(),
            new { arrivalId = arrival.Id, patientId, token, possibleMlc = body.PossibleMlc, registeredBy = author.StaffId, registeredRole = DeskRoles.First(author.Roles.Contains), broughtDead = body.BroughtDeadAwaitingDoctor, isUnknown = body.IsUnknown }), cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, Changes.DisplayType, "display", arrival.Id.ToString(),
            Changes.ForDisplay(token, body.BroughtDeadAwaitingDoctor ? "awaiting_death_confirmation" : "waiting", null)), cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrival.Id}", Response(arrival, label));
    }

    private static Patient NewPatient(Guid id, NewPatientRequest p, bool unknown, DateTimeOffset now, Guid author) => new()
    {
        Id = id,
        Uhid = Identity.Blank(p.Uhid) ? null : p.Uhid!.Trim(),
        UhidSource = Identity.Blank(p.Uhid) ? null : "ehealth_search",
        Name = unknown && Identity.Blank(p.Name) ? null : p.Name?.Trim(),
        Sex = p.Sex!,
        BirthDate = unknown ? null : p.BirthDate,
        AgeEstimateYears = p.AgeEstimateYears,
        Phone = Identity.Blank(p.Phone) ? null : p.Phone!.Trim(),
        Address = Identity.Blank(p.Address) ? null : p.Address!.Trim(),
        IsUnknown = unknown,
        IdentifyingMarks = unknown ? p.IdentifyingMarks : null,
        CreatedAt = now,
        CreatedBy = author,
    };

    /// <summary>The server's daily token: one atomic counter per site and IST day, rolled back with the request if it fails.</summary>
    private static async Task<string> NextTokenAsync(RequestTransaction transaction, Guid siteId, DateOnly day, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("""
            insert into registration.token_counter (site_id, day, last_no) values ($1, $2, 1)
            on conflict (site_id, day) do update set last_no = registration.token_counter.last_no + 1
            returning last_no
            """, siteId, day);
        return ((int)(await command.ExecuteScalarAsync(cancel))!).ToString("D3");
    }

    internal static object Response(Arrival arrival, string patientLabel) => new
    {
        arrivalId = arrival.Id,
        patientId = arrival.PatientId,
        patientLabel,
        token = arrival.Token,
        arrivedAt = arrival.ArrivedAt,
        status = arrival.BroughtDeadFlag ? "awaiting_death_confirmation" : "waiting",
        currentZone = (string?)null,
        nextRetriageDueAt = (DateTimeOffset?)null,
        version = arrival.Version,
    };

    private static async Task<IResult> SlipAsync(Guid arrivalId, HttpContext http, RegistrationDbContext db, ICommandAuthor authors, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(FrontRoles))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Not allowed");
        }

        if (await db.Arrivals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Content(SlipPage.Render(arrival.Token, arrival.ArrivedAt), "text/html; charset=utf-8");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Z0-9]{1,4}-\d{1,4}$")]
    private static partial System.Text.RegularExpressions.Regex TokenShape();
}
