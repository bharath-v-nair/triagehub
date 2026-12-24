using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

internal sealed record RecordCallRequest(string? Action, DateTimeOffset? PerformedAt);

internal sealed record RecordLwbsRequest(DateTimeOffset? PerformedAt);

/// <summary>
/// Left without being seen (ADR 0026). A nurse or doctor calls a waiting patient; after <see cref="PresumedLeftAfter"/> counted calls
/// the board asks for a hall check ("presumed left"), which changes nothing about urgency. "Still here" (or a triage, or a doctor
/// contact) sets the count back to 0. A nurse or doctor confirms LWBS: a Left ED row of kind <c>lwbs</c>, with no disposition, closes
/// the arrival. Fail safe: Red, "no signs of life", doctor-seen and decided patients are never called or closed this way.
/// </summary>
internal static class LwbsEndpoints
{
    public const int PresumedLeftAfter = 3;

    /// <summary>A call this soon after the last counted one is a re-press, not another call (ADR 0016's banner time).</summary>
    private static readonly TimeSpan CallGap = TimeSpan.FromMinutes(2);

    /// <summary>ADR 0024's "open over 24 h": the age alone is the evidence, no calls needed.</summary>
    private static readonly TimeSpan OpenTooLong = TimeSpan.FromHours(24);

    private static readonly string[] FloorStaff = ["Nurse", "Doctor"];
    private static readonly string[] Actions = ["called", "still_here"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/arrivals/{arrivalId:guid}/calls", CallAsync);
        api.MapPost("/arrivals/{arrivalId:guid}/lwbs", ConfirmAsync);
    }

    internal static bool PresumedLeft(int unansweredCalls) => unansweredCalls >= PresumedLeftAfter;

    /// <summary>
    /// The patient was here at <paramref name="at"/>: unanswered calls go back to 0, and a call made at or before that time (an offline
    /// tablet syncing late) is never counted afterwards (ADR 0026 §4).
    /// </summary>
    internal static void Present(ArrivalState state, DateTimeOffset at)
    {
        state.UnansweredCalls = 0;
        state.LastCalledAt = null;
        state.LastPresentAt = state.LastPresentAt is { } seen && seen > at ? seen : at;
    }

    private static async Task<IResult> CallAsync(
        Guid arrivalId, RecordCallRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, TimeProvider time, IIdGenerator ids, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(FloorStaff))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a nurse or a doctor calls a patient");
        }

        if (!Actions.Contains(body.Action))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "action is called or still_here");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        var refusal = await NotCallableAsync(db, arrival, state, cancel);
        // "Still here" is never refused while the arrival is open: it only clears a prompt, so it must work even after a doctor's note.
        if (refusal is not null && (body.Action == "called" || refusal == "left_ed_exists"))
        {
            return Problems.Result(StatusCodes.Status409Conflict, refusal, Refusals[refusal]);
        }

        if (body.Action == "called" && state.LatestTriageId is null)
        {
            // Not yet triaged: the board says "triage overdue", and the TV drops a walk-out after 24 h (no state row kept for it).
            return Problems.Result(StatusCodes.Status409Conflict, "not_triaged", "Triage the patient first; an untriaged patient is called for triage");
        }

        var now = time.GetUtcNow();
        var flags = new List<string>();
        var at = ClinicalTime.Resolve(body.PerformedAt ?? now, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);
        // A time the server cannot check (no device clock sent) counts as received: back-dated times never make 3 calls in a second.
        var countAt = flags.Contains("device_time_missing") ? now : at;
        var counted = body.Action == "called"
            && (state.LastPresentAt is not { } present || countAt > present)
            && (state.LastCalledAt is not { } last || (countAt - last).Duration() >= CallGap);
        if (counted)
        {
            state.UnansweredCalls++;
            state.LastCalledAt = state.LastCalledAt is { } previous && previous > countAt ? previous : countAt;
        }
        else if (body.Action == "still_here")
        {
            // Back in the queue as they were: zone, arrival time and re-triage clock were never touched (ADR 0026 §4).
            Present(state, at > now ? now : at);
        }

        db.Calls.Add(new PatientCall
        {
            Id = ids.NewId(),
            ArrivalId = arrivalId,
            SiteId = author.SiteId,
            Action = body.Action!,
            Counted = counted,
            ByStaffId = author.StaffId,
            Role = author.InRole("Doctor") ? "Doctor" : "Nurse",
            At = at,
            ReceivedAt = now,
            ValidationFlags = [.. flags],
            Signature = author.Signature,
        });
        await db.SaveChangesAsync(cancel);
        var presumedLeft = PresumedLeft(state.UnansweredCalls);
        if (counted || body.Action == "still_here")
        {
            // A re-press changes nothing on any board: no change sent.
            await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "PatientCalled", "arrival", arrivalId.ToString(),
                new { arrivalId, calls = state.UnansweredCalls, presumedLeft }), cancel);
        }
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/calls", new { arrivalId, action = body.Action, counted, calls = state.UnansweredCalls, presumedLeft, lastCalledAt = state.LastCalledAt });
    }

    /// <summary>A nurse or doctor confirms the patient left, after a hall check: allowed after 3 counted calls or 24 h open (ADR 0026 §5).</summary>
    private static async Task<IResult> ConfirmAsync(
        Guid arrivalId, RecordLwbsRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, SyncConflicts conflicts, TimeProvider time, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(FloorStaff))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a nurse or a doctor confirms a patient has left");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        if (await RefusalAsync(db, arrival, state, cancel) is { } refused)
        {
            return refused;
        }

        var now = time.GetUtcNow();
        if (!PresumedLeft(state.UnansweredCalls) && now - arrival.ArrivedAt <= OpenTooLong)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "calls_required", $"Call the patient {PresumedLeftAfter} times, then check the hall, before confirming they left");
        }

        var flags = new List<string>();
        var at = ClinicalTime.Resolve(body.PerformedAt ?? now, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);
        // Never before the arrival or the last counted call: an impossible LWBS time would make an impossible wait in reports.
        var floor = state.LastCalledAt is { } called && called > arrival.ArrivedAt ? called : arrival.ArrivedAt;
        if (at < floor)
        {
            at = floor;
            flags.Add("before_last_call");
        }

        DispositionEndpoints.Leave(db, state, author, at, now, flags, "lwbs");
        await ZoneConflicts.EndVisitAsync(conflicts, author.SiteId, arrivalId, author.StaffId, cancel);
        await db.SaveChangesAsync(cancel);
        await arrivals.BumpVersionAsync(arrivalId, cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "LeftEd", "arrival", arrivalId.ToString(), new { arrivalId }), cancel);
        await DisplayEndpoints.EnqueueAsync(outbox, db, arrival, cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/lwbs", new { arrivalId, at, kind = "lwbs", status = state.Status });
    }

    private static readonly Dictionary<string, string> Refusals = new()
    {
        ["left_ed_exists"] = "Left ED is already recorded",
        ["decision_exists"] = "A doctor has decided; record Left ED instead",
        ["doctor_seen"] = "A doctor has seen this patient; the doctor records absconded or LAMA",
        ["not_callable"] = "A Red or no-signs-of-life patient who is missing is recorded by a doctor",
        ["not_triaged"] = "Triage the patient first",
    };

    private static async Task<IResult?> RefusalAsync(TriageDbContext db, ArrivalRef arrival, ArrivalState state, CancellationToken cancel) =>
        await NotCallableAsync(db, arrival, state, cancel) is { } code ? Problems.Result(StatusCodes.Status409Conflict, code, Refusals[code]) : null;

    /// <summary>
    /// Why this patient cannot be called or closed as LWBS (a 409 code), else null (ADR 0026 §2, §5). Also tells the arrival detail
    /// whether to offer Call, so the screen and the API never disagree. <paramref name="state"/> null: not triaged, nothing recorded yet.
    /// </summary>
    internal static async Task<string?> NotCallableAsync(TriageDbContext db, ArrivalRef arrival, ArrivalState? state, CancellationToken cancel)
    {
        if (state?.Status == "closed" || await db.Exits.AnyAsync(e => e.ArrivalId == arrival.Id, cancel))
        {
            return "left_ed_exists";
        }

        if (state?.Status == "decided" || await db.Dispositions.AnyAsync(d => d.ArrivalId == arrival.Id, cancel))
        {
            return "decision_exists";
        }

        if (state?.FirstDoctorAt is not null || state?.Status == "in_treatment")
        {
            return "doctor_seen";
        }

        // Red as ADR 0024 counts it (zone, rules or a nurse's lowering of Red), and "no signs of life": the doctor's to record.
        var latest = state?.LatestTriageId is { } id ? await db.Triages.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancel) : null;
        var red = state?.CurrentZone is "red" or "black" || latest is not null && (latest.SuggestedZone == "red" || latest.ServerZone == "red" || latest.ConfirmedZone == "red");
        return red || arrival.BroughtDeadFlag || state?.Status == "awaiting_death_confirmation" ? "not_callable" : null;
    }
}
