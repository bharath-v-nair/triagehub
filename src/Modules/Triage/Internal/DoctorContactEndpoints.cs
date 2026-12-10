using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

internal sealed record SeenRequest(DateTimeOffset? PerformedAt, Guid? DoctorId, DateTimeOffset? EnteredAt);

internal sealed record AmendContactRequest(Guid? DoctorId, DateTimeOffset? PerformedAt, DateTimeOffset? EnteredAt, string? Reason);

/// <summary>
/// "Doctor seen" (ADR 0020 §3, LLD §4.3): first doctor contact, recorded by the doctor or by a nurse for a named doctor on
/// shift, at the time it happened (never in the future, at most 60 minutes before it was entered). Every entry is stored
/// (ADR 0015 B6); one that breaks a rule is flagged and not applied, so the arrival stays "not seen" (fail safe, hazard H27).
/// The doctor, or a nurse with a reason, corrects the doctor or the time by an amendment; the original is never touched.
/// </summary>
internal static class DoctorContactEndpoints
{
    private static readonly string[] Recorders = ["Nurse", "Doctor"];
    private static readonly TimeSpan LongestBack = TimeSpan.FromMinutes(60);

    /// <summary>Flags that keep an entry from changing the arrival.</summary>
    private static readonly string[] Blocking = ["performed_at_in_future", "performed_over_60_min_before_entry", "doctor_not_on_shift", "after_disposition"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/arrivals/{arrivalId:guid}/seen", SeenAsync);
        api.MapGet("/arrivals/{arrivalId:guid}/doctor-contacts", ListAsync);
        api.MapPost("/arrivals/{arrivalId:guid}/doctor-contacts/{contactId:guid}/amendments", AmendAsync);
    }

    private static async Task<IResult> SeenAsync(
        Guid arrivalId, SeenRequest? body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors, IArrivals arrivals,
        IStaffDirectory staff, TimeProvider time, IIdGenerator ids, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Recorders))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a doctor or a nurse records doctor contact");
        }

        if ((body?.DoctorId ?? (author.InRole("Doctor") ? author.StaffId : null)) is not { } doctorId)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "doctorId is required when a nurse records doctor contact");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        // A disposition already records contact; a second "seen" is a double tap or another doctor: a correction is an amendment.
        if (state.Status == "closed" || await db.Contacts.AnyAsync(c => c.ArrivalId == arrivalId && c.Applied, cancel))
        {
            return TypedResults.NoContent();
        }

        var now = time.GetUtcNow();
        var flags = new List<string>();
        var at = ClinicalTime.Resolve(body?.PerformedAt ?? now, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);
        var entered = EnteredAt(body?.EnteredAt, http, now);
        if (entered - at > LongestBack)
        {
            flags.Add("performed_over_60_min_before_entry");
        }

        var contact = await RecordAsync(db, staff, ids, author, state, doctorId, at, entered, now, null, null, flags, cancel);
        await ApplyAsync(db, state, contact, outbox, arrival, cancel);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> AmendAsync(
        Guid arrivalId, Guid contactId, AmendContactRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, IStaffDirectory staff, TimeProvider time, IIdGenerator ids, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Recorders))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a doctor or a nurse corrects doctor contact");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival
            || await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == contactId && c.ArrivalId == arrivalId, cancel) is not { } original)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Doctor contact not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        var now = time.GetUtcNow();
        var flags = new List<string>();
        var at = body.PerformedAt is { } performedAt ? ClinicalTime.Resolve(performedAt, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags) : original.PerformedAt;
        if (string.IsNullOrWhiteSpace(body.Reason))
        {
            // The doctor may correct their own record without one; a nurse's correction needs a reason (ADR 0020 §3).
            flags.Add("amend_reason_missing");
        }

        var contact = await RecordAsync(db, staff, ids, author, state, body.DoctorId ?? original.DoctorId, at, EnteredAt(body.EnteredAt, http, now), now,
            original.Id, body.Reason, flags, cancel, blockedWithoutReason: !author.InRole("Doctor"));
        await ApplyAsync(db, state, contact, outbox, arrival, cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/doctor-contacts", Contact(contact, []));
    }

    private static async Task<IResult> ListAsync(Guid arrivalId, HttpContext http, TriageDbContext db, ICommandAuthor authors, IArrivals arrivals, CancellationToken cancel)
    {
        if (await DoctorEndpoints.ReadableAsync(arrivalId, http, authors, arrivals, cancel) is { } refused)
        {
            return refused;
        }

        // Ids made in the same millisecond are not ordered (UUIDv7's random tail), so an original lists before its corrections when the times tie.
        var items = await db.Contacts.AsNoTracking().Where(c => c.ArrivalId == arrivalId)
            .OrderBy(c => c.ReceivedAt).ThenBy(c => c.AmendsId != null).ThenBy(c => c.Id).ToListAsync(cancel);
        var amendedBy = items.Where(c => c.AmendsId is not null).ToLookup(c => c.AmendsId!.Value, c => c.Id);
        return TypedResults.Ok(new { items = items.Select(c => Contact(c, [.. amendedBy[c.Id]])) });
    }

    /// <summary>When the entry was made on the device: the time sent (skew-corrected), else when the server received it.</summary>
    private static DateTimeOffset EnteredAt(DateTimeOffset? enteredAt, HttpContext http, DateTimeOffset now) =>
        enteredAt is { } at ? ClinicalTime.Resolve(at, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, []) : now;

    private static async Task<DoctorContact> RecordAsync(
        TriageDbContext db, IStaffDirectory staff, IIdGenerator ids, CommandAuthor author, ArrivalState state, Guid doctorId, DateTimeOffset at, DateTimeOffset entered,
        DateTimeOffset now, Guid? amends, string? reason, List<string> flags, CancellationToken cancel, bool blockedWithoutReason = false)
    {
        // On shift when the contact happened or when it was entered: a doctor may sign in after seeing the patient, or sign out before a late correction.
        if (!await staff.IsDoctorOnShiftAsync(doctorId, author.SiteId, [at, entered], cancel))
        {
            flags.Add("doctor_not_on_shift");
        }

        if (state.Status == "closed")
        {
            flags.Add("after_disposition");
        }

        var contact = new DoctorContact
        {
            Id = ids.NewId(),
            ArrivalId = state.ArrivalId,
            SiteId = author.SiteId,
            DoctorId = doctorId,
            PerformedAt = at,
            EnteredAt = entered,
            ReceivedAt = now,
            EnteredBy = author.StaffId,
            EnteredByRole = author.InRole("Doctor") ? "Doctor" : "Nurse",
            AmendsId = amends,
            AmendReason = reason,
            Applied = !flags.Intersect(Blocking).Any() && !(blockedWithoutReason && flags.Contains("amend_reason_missing")),
            ValidationFlags = [.. flags],
            Signature = author.Signature,
        };
        db.Contacts.Add(contact);
        return contact;
    }

    /// <summary>An applied contact names the responsible doctor and sets first doctor contact; the earliest doctor record still wins (LLD §4.4).</summary>
    private static async Task ApplyAsync(TriageDbContext db, ArrivalState state, DoctorContact contact, Outbox outbox, ArrivalRef arrival, CancellationToken cancel)
    {
        if (contact.Applied)
        {
            var assessed = await db.Assessments.Where(a => a.ArrivalId == contact.ArrivalId).MinAsync(a => (DateTimeOffset?)a.PerformedAt, cancel);
            var treated = await db.Treatments.Where(t => t.ArrivalId == contact.ArrivalId).MinAsync(t => (DateTimeOffset?)t.GivenAt, cancel);
            state.FirstDoctorAt = new[] { contact.PerformedAt, assessed, treated }.Where(t => t is not null).Min();
            state.ResponsibleDoctorId = contact.DoctorId;
            // The patient is here: unanswered calls no longer count (ADR 0026 §4).
            LwbsEndpoints.Present(state, contact.PerformedAt);
            state.Status = state.Status == "waiting" ? "in_treatment" : state.Status;
            // A contact entered after the decision never moves the stage back from decided (ADR 0025).
            state.Stage = state.Stage is "registered" or "triaged" ? "seen" : state.Stage;
        }

        await db.SaveChangesAsync(cancel);
        if (contact.Applied)
        {
            await outbox.EnqueueAsync(new OutboxEvent(state.SiteId, "ArrivalSeen", "arrival", contact.ArrivalId.ToString(),
                new { arrivalId = contact.ArrivalId, status = state.Status, doctorId = contact.DoctorId, contactId = contact.Id }), cancel);
            await DisplayEndpoints.EnqueueAsync(outbox, db, arrival, cancel);
        }
    }

    private static object Contact(DoctorContact c, Guid[] amendedBy) => new
    {
        contactId = c.Id,
        c.DoctorId,
        c.PerformedAt,
        c.EnteredAt,
        c.ReceivedAt,
        c.EnteredBy,
        c.EnteredByRole,
        c.AmendsId,
        c.AmendReason,
        c.Applied,
        c.ValidationFlags,
        amendedBy,
    };
}
