using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

internal sealed record RecordDispositionRequest(string? Kind, string? Note, DateTimeOffset? PerformedAt);

internal sealed record SeenRequest(DateTimeOffset? PerformedAt);

/// <summary>
/// The status state machine (review S12; LLD §4.3): first triage → <c>waiting</c>; first doctor contact (<c>/seen</c>) →
/// <c>in_treatment</c>; disposition → <c>closed</c>. A desk "brought dead" flag starts at <c>awaiting_death_confirmation</c>
/// until a doctor's disposition. Re-triage reminders cover every open status with a due time: <c>waiting</c>, <c>in_treatment</c>,
/// and a triaged arrival still flagged brought dead (a living patient wrongly flagged must not drop off the list).
/// </summary>
internal static class DispositionEndpoints
{
    private static readonly string[] Doctor = ["Doctor"];
    private static readonly string[] SiteStaff = ["DEO", "Nurse", "Doctor", "HospitalManager"];
    private static readonly string[] Kinds =
        ["admitted_ward", "admitted_icu", "discharged", "referred_higher_centre", "lama_dama", "absconded", "died_in_ed", "brought_dead", "sent_to_op_fast_track"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/arrivals/{arrivalId:guid}/seen", SeenAsync);
        api.MapPost("/arrivals/{arrivalId:guid}/disposition", DisposeAsync);
        api.MapGet("/board/retriage", RetriageListAsync);
        DisplayEndpoints.Map(api);
    }

    private static async Task<IResult> SeenAsync(
        Guid arrivalId, SeenRequest? body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors, IArrivals arrivals,
        TimeProvider time, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Doctor))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a doctor records first contact");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        if (state.Status == "closed" || state.FirstDoctorAt is not null)
        {
            return TypedResults.NoContent();
        }

        var now = time.GetUtcNow();
        state.FirstDoctorAt = ClinicalTime.Resolve(body?.PerformedAt ?? now, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, []);
        state.Status = state.Status == "waiting" ? "in_treatment" : state.Status;
        state.Stage = "seen";
        await db.SaveChangesAsync(cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "ArrivalSeen", "arrival", arrivalId.ToString(), new { arrivalId, status = state.Status }), cancel);
        await DisplayEndpoints.EnqueueAsync(outbox, db, arrival, cancel);
        return TypedResults.NoContent();
    }

    /// <summary>One-time append by a doctor (ADR 0015 B7): the first wins; a second gets 409 and a <c>sync_conflict</c> row, committed with the 409.</summary>
    private static async Task<IResult> DisposeAsync(
        Guid arrivalId, RecordDispositionRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, TimeProvider time, Outbox outbox, SyncConflicts conflicts, CancellationToken cancel)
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

        // Only a doctor's death disposition sets Black (ADR 0015 B10).
        if (body.Kind is "died_in_ed" or "brought_dead")
        {
            (state.CurrentZone, state.CurrentZoneAt) = ("black", at);
        }

        (state.Status, state.Stage, state.NextRetriageDueAt) = ("closed", "closed", null);
        await db.SaveChangesAsync(cancel);
        await arrivals.BumpVersionAsync(arrivalId, cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "DispositionRecorded", "arrival", arrivalId.ToString(), new { arrivalId, kind = body.Kind, zone = state.CurrentZone }), cancel);
        await DisplayEndpoints.EnqueueAsync(outbox, db, arrival, cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/disposition", new { arrivalId, kind = body.Kind, at, status = state.Status, zone = state.CurrentZone });
    }

    /// <summary>Open arrivals (not closed) due within 5 minutes or overdue, computed from the clock at each call (N31).</summary>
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
            .Where(s => s.SiteId == author.SiteId && s.Status != "closed" && (s.LatestTriageId != null || s.NextRetriageDueAt != null)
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
