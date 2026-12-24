using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

internal sealed record RecordDispositionRequest(string? Kind, string? Note, DateTimeOffset? PerformedAt);

internal sealed record RecordLeftEdRequest(DateTimeOffset? PerformedAt);

/// <summary>
/// The status state machine (review S12; LLD §4.3; ADR 0025): first triage → <c>waiting</c>; first doctor contact (<c>/seen</c>) →
/// <c>in_treatment</c>; disposition (the doctor's decision) → <c>decided</c>; Left ED → <c>closed</c>. A desk "brought dead" flag starts at <c>awaiting_death_confirmation</c>
/// until a doctor's disposition. Re-triage reminders cover every open status with a due time: <c>waiting</c>, <c>in_treatment</c>,
/// and a triaged arrival still flagged brought dead (a living patient wrongly flagged must not drop off the list).
/// </summary>
internal static class DispositionEndpoints
{
    private static readonly string[] Doctor = ["Doctor"];
    private static readonly string[] SiteStaff = ["DEO", "Nurse", "Doctor", "HospitalManager"];
    private static readonly string[] FloorStaff = ["Nurse", "Doctor"];
    private static readonly string[] Kinds =
        ["admitted_ward", "admitted_icu", "discharged", "referred_higher_centre", "lama_dama", "absconded", "died_in_ed", "brought_dead", "sent_to_op_fast_track"];

    public static void Map(IEndpointRouteBuilder api)
    {
        DoctorContactEndpoints.Map(api);
        api.MapPost("/arrivals/{arrivalId:guid}/disposition", DisposeAsync);
        api.MapPost("/arrivals/{arrivalId:guid}/left-ed", LeftEdAsync);
        api.MapGet("/board/retriage", RetriageListAsync);
        DisplayEndpoints.Map(api);
    }

    /// <summary>
    /// One-time append by a doctor (ADR 0015 B7): the first wins; a second gets 409 and a <c>sync_conflict</c> row, committed with the 409.
    /// A death needs the doctor's PIN again (ADR 0027 §2): without a fresh confirmation it is 403 <c>pin_required</c> and nothing is
    /// written, so the patient stays on the boards as living (fail safe).
    /// </summary>
    private static async Task<IResult> DisposeAsync(
        Guid arrivalId, RecordDispositionRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, RequestSession session, IPinConfirmations pins, TimeProvider time, Outbox outbox, SyncConflicts conflicts, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Doctor))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a doctor records a disposition");
        }

        if (!Kinds.Contains(body.Kind))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Unknown disposition kind");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var now = time.GetUtcNow();
        var flags = new List<string>();
        var at = ClinicalTime.Resolve(body.PerformedAt ?? now, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);
        if (await db.Dispositions.AsNoTracking().FirstOrDefaultAsync(d => d.ArrivalId == arrivalId, cancel) is { } first)
        {
            var conflictId = await conflicts.RecordAsync(author.SiteId, arrivalId, "second_disposition", $"disposition:{first.ArrivalId}",
                http.Request.Headers[IdempotencyHeaders.Key].ToString(), new { kind = body.Kind, doctorId = author.StaffId, at, hasNote = !string.IsNullOrWhiteSpace(body.Note) }, cancel);
            return Problems.Result(StatusCodes.Status409Conflict, "disposition_exists", $"A disposition is already recorded; this one is kept as conflict {conflictId}");
        }

        // After the second-disposition check, so a late death still leaves its sync_conflict row (ADR 0015 B7); still under the
        // arrival lock and before any write, so a missing PIN step writes nothing.
        if (IsDeath(body.Kind) && !(session.SessionId is { } sessionId && await pins.TakeAsync(sessionId, cancel)))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "pin_required", "Re-enter your PIN to record a death");
        }

        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        if (body.Kind != "absconded")
        {
            state.FirstDoctorAt ??= at;
        }

        db.Dispositions.Add(new Disposition
        {
            ArrivalId = arrivalId,
            SiteId = author.SiteId,
            Kind = body.Kind!,
            At = at,
            ReceivedAt = now,
            DoctorId = author.StaffId,
            FirstDoctorAt = state.FirstDoctorAt,
            Note = body.Note,
            ValidationFlags = [.. flags],
            Signature = author.Signature,
        });

        // Only a doctor's death disposition sets Black (ADR 0015 B10); a death stops the re-triage timer. Any other decision keeps
        // the timer running: the patient is still in the ED until Left ED (ADR 0025 §7, fail safe).
        if (IsDeath(body.Kind))
        {
            (state.CurrentZone, state.CurrentZoneAt, state.NextRetriageDueAt) = ("black", at, null);
        }

        if (IsDeath(body.Kind) || body.Kind == "absconded")
        {
            await ZoneConflicts.EndVisitAsync(conflicts, author.SiteId, arrivalId, author.StaffId, cancel);
        }

        (state.Status, state.Stage) = ("decided", "decided");
        // Absconded: the patient has already gone, so the decision is also the exit (ADR 0025 §4).
        if (body.Kind == "absconded")
        {
            Leave(db, state, author, at, now, flags);
        }

        await db.SaveChangesAsync(cancel);
        await arrivals.BumpVersionAsync(arrivalId, cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "DispositionRecorded", "arrival", arrivalId.ToString(), new { arrivalId, kind = body.Kind, zone = state.CurrentZone }), cancel);
        await DisplayEndpoints.EnqueueAsync(outbox, db, arrival, cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/disposition", new { arrivalId, kind = body.Kind, at, status = state.Status, zone = state.CurrentZone });
    }

    /// <summary>
    /// The patient left the ED (ADR 0025): a nurse or a doctor, once, after the disposition; only this closes the arrival. Fail safe: with no
    /// decision yet it is refused (409), so a tap never takes an undecided patient off the boards. A time before the decision is kept at the
    /// decision's time and flagged.
    /// </summary>
    private static async Task<IResult> LeftEdAsync(
        Guid arrivalId, RecordLeftEdRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, SyncConflicts conflicts, TimeProvider time, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(FloorStaff))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a nurse or a doctor records that a patient left the ED");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        if (await db.Dispositions.AsNoTracking().FirstOrDefaultAsync(d => d.ArrivalId == arrivalId, cancel) is not { } decision)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "decision_required", "A doctor records the disposition before the patient leaves the ED");
        }

        if (await db.Exits.AnyAsync(e => e.ArrivalId == arrivalId, cancel))
        {
            return Problems.Result(StatusCodes.Status409Conflict, "left_ed_exists", "Left ED is already recorded");
        }

        var now = time.GetUtcNow();
        var flags = new List<string>();
        var at = ClinicalTime.Resolve(body.PerformedAt ?? now, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);
        if (at < decision.At)
        {
            (at, flags) = (decision.At, [.. flags, "left_before_decision"]);
        }

        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        Leave(db, state, author, at, now, flags);
        await ZoneConflicts.EndVisitAsync(conflicts, author.SiteId, arrivalId, author.StaffId, cancel);
        await db.SaveChangesAsync(cancel);
        await arrivals.BumpVersionAsync(arrivalId, cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "LeftEd", "arrival", arrivalId.ToString(), new { arrivalId }), cancel);
        await DisplayEndpoints.EnqueueAsync(outbox, db, arrival, cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/left-ed", new { arrivalId, at, status = state.Status });
    }

    internal static bool IsDeath(string? kind) => kind is "died_in_ed" or "brought_dead";

    internal static void Leave(TriageDbContext db, ArrivalState state, CommandAuthor author, DateTimeOffset at, DateTimeOffset now, List<string> flags, string kind = "after_decision")
    {
        db.Exits.Add(new EdExit
        {
            ArrivalId = state.ArrivalId,
            Kind = kind,
            SiteId = author.SiteId,
            At = at,
            ReceivedAt = now,
            RecordedBy = author.StaffId,
            RecordedByRole = author.InRole("Doctor") ? "Doctor" : "Nurse",
            ValidationFlags = [.. flags],
            Signature = author.Signature,
        });
        (state.Status, state.Stage, state.NextRetriageDueAt) = ("closed", "closed", null);
    }

    /// <summary>
    /// Open arrivals (not closed) due within 5 minutes or overdue, computed from the clock at each call (N31). A decided patient still in the
    /// ED stays on the list (ADR 0025 §7); only a death decision (Black, no timer) leaves it.
    /// </summary>
    private static async Task<IResult> RetriageListAsync(HttpContext http, TriageDbContext db, ICommandAuthor authors, IArrivals arrivals, TimeProvider time, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(SiteStaff))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Site staff only");
        }

        var now = time.GetUtcNow();
        var horizon = now + RetriageTimer.DueSoon;
        // The fail-safe due time (also the checker's): a missing or too-late due time puts the arrival on the list sooner.
        var pulledIn = horizon - RetriageTimer.LongestInterval;
        var due = (await db.States.AsNoTracking()
            .Where(s => s.SiteId == author.SiteId && s.Status != "closed" && !(s.Status == "decided" && s.CurrentZone == "black")
                        && (s.LatestTriageId != null || s.NextRetriageDueAt != null)
                        && (s.NextRetriageDueAt == null || s.NextRetriageDueAt <= horizon || s.CurrentZoneAt <= pulledIn))
            .ToListAsync(cancel))
            .Select(s => (State: s, DueAt: RetriageTimer.EffectiveDue(s.NextRetriageDueAt, s.CurrentZoneAt)))
            .Where(d => d.DueAt <= horizon)
            .OrderBy(d => d.DueAt)
            .ToList();
        var tokens = (await arrivals.ListAsync(due.Select(d => d.State.ArrivalId).ToArray(), cancel)).ToDictionary(a => a.Id, a => a.Token);
        return TypedResults.Ok(new
        {
            items = due.Select(d => new
            {
                arrivalId = d.State.ArrivalId,
                token = tokens.GetValueOrDefault(d.State.ArrivalId),
                zone = d.State.CurrentZone,
                status = d.State.Status,
                stage = d.State.Stage,
                nextRetriageDueAt = d.DueAt,
                timerState = RetriageTimer.State(d.DueAt, now),
            }),
        });
    }
}
