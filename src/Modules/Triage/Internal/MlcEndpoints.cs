using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

internal sealed record RecordMlcRequest(string? Action, DateTimeOffset? At, string? Note);

/// <summary>
/// The MLC flag (ADR 0017, LLD §4.8): the desk, a nurse or a doctor raises possible MLC; only a doctor confirms or clears it.
/// Each action is an append-only <c>mlc_event</c>; <c>arrival_state.mlc_status</c> follows them, fail safe: a raise never
/// lowers a confirmed MLC, and a clear without a reason is stored, flagged, and clears nothing.
/// </summary>
internal static class MlcEndpoints
{
    private static readonly string[] Raisers = ["DEO", "Nurse", "Doctor"];
    private static readonly string[] Actions = ["raised", "confirmed", "cleared"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/arrivals/{arrivalId:guid}/mlc", RecordAsync);
        api.MapGet("/arrivals/{arrivalId:guid}/mlc", ListAsync);
    }

    private static async Task<IResult> RecordAsync(
        Guid arrivalId, RecordMlcRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, TimeProvider time, IIdGenerator ids, Outbox outbox, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(Raisers))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only the desk, a nurse or a doctor raises MLC");
        }

        if (body is not { Action: { } action, At: { } at } || !Actions.Contains(action))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "action (raised, confirmed, cleared) and at are required");
        }

        if (action != "raised" && !author.InRole(DoctorEndpoints.Doctor))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only a doctor confirms or clears MLC");
        }

        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        await TriageEndpoints.LockAsync(transaction, arrivalId, cancel);
        var now = time.GetUtcNow();
        var flags = new List<string>();
        var when = ClinicalTime.Resolve(at, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);
        var role = action == "raised" ? Raisers.First(author.Roles.Contains) : "Doctor";
        var mlc = await AppendAsync(db, ids, arrival, action, author.StaffId, role, when, now, body.Note, flags, author.Signature, cancel);
        await db.SaveChangesAsync(cancel);
        await outbox.EnqueueAsync(new OutboxEvent(author.SiteId, "MlcChanged", "arrival", arrivalId.ToString(), new { arrivalId, mlc.Action, mlc.Status }), cancel);
        return TypedResults.Created($"/api/v1/arrivals/{arrivalId}/mlc", Event(mlc));
    }

    private static async Task<IResult> ListAsync(
        Guid arrivalId, HttpContext http, TriageDbContext db, ICommandAuthor authors, IArrivals arrivals, AuditWriter audit, CancellationToken cancel)
    {
        if (await DoctorEndpoints.ReadableAsync(arrivalId, http, authors, arrivals, cancel) is { } refused)
        {
            return refused;
        }

        var items = await db.MlcEvents.AsNoTracking().Where(m => m.ArrivalId == arrivalId).OrderBy(m => m.ReceivedAt).ThenBy(m => m.Id).ToListAsync(cancel);
        await DoctorEndpoints.ViewedAsync(audit, "triage.mlc_event", arrivalId, items.Count, cancel);
        return TypedResults.Ok(new { items = items.Select(Event) });
    }

    /// <summary>Adds the event and moves the arrival's MLC status (caller saves). Statuses: none → possible → confirmed → cleared.</summary>
    internal static async Task<MlcEvent> AppendAsync(
        TriageDbContext db, IIdGenerator ids, ArrivalRef arrival, string action, Guid staffId, string role, DateTimeOffset at, DateTimeOffset now,
        string? note, List<string> flags, string? signature, CancellationToken cancel, Guid? id = null)
    {
        var state = await TriageEndpoints.StateAsync(db, arrival, cancel);
        if (action == "cleared" && string.IsNullOrWhiteSpace(note))
        {
            flags.Add("reason_missing");
        }

        state.MlcStatus = (action, state.MlcStatus) switch
        {
            ("confirmed", _) => "confirmed",
            ("cleared", _) when !flags.Contains("reason_missing") => "cleared",
            ("raised", "none" or "cleared") => "possible",
            // A raise never lowers a confirmed MLC; an unexplained clear leaves the status as it was (fail safe).
            (_, var current) => current,
        };
        var mlc = new MlcEvent
        {
            Id = id ?? ids.NewId(),
            ArrivalId = arrival.Id,
            SiteId = arrival.SiteId,
            Action = action,
            Status = state.MlcStatus,
            ByStaffId = staffId,
            Role = role,
            At = at,
            ReceivedAt = now,
            Note = note,
            ValidationFlags = [.. flags],
            Signature = signature,
        };
        db.MlcEvents.Add(mlc);
        return mlc;
    }

    internal static object Event(MlcEvent m) => new
    {
        mlcEventId = m.Id,
        m.Action,
        m.At,
        m.Note,
        m.ByStaffId,
        m.Role,
        m.Status,
        m.ValidationFlags,
    };
}

/// <summary>
/// Possible MLC ticked at the desk (ADR 0017): Registration puts it in its <c>ArrivalRegistered</c> event; this handler
/// (outbox dispatcher, system scope) appends the <c>raised</c> event in Triage, which owns the MLC record.
/// </summary>
internal sealed class MlcRaisedAtRegistrationHandler(TriageDbContext db, IArrivals arrivals, IIdGenerator ids, TimeProvider time, Outbox outbox) : IOutboxHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task HandleAsync(OutboxMessage message, RequestTransaction transaction, CancellationToken cancellationToken)
    {
        if (message.Type != "ArrivalRegistered"
            || JsonSerializer.Deserialize<Registered>(message.Payload, Json) is not { PossibleMlc: true } registered
            || await arrivals.FindAsync(Guid.Parse(message.EntityId), cancellationToken) is not { } arrival)
        {
            return;
        }

        // The event takes the outbox message's id, so a message handled twice adds one event.
        await TriageEndpoints.LockAsync(transaction, arrival.Id, cancellationToken);
        if (await db.MlcEvents.AnyAsync(m => m.Id == message.Id, cancellationToken))
        {
            return;
        }

        List<string> flags = registered.RegisteredBy is null ? ["author_unknown"] : [];
        var mlc = await MlcEndpoints.AppendAsync(db, ids, arrival, "raised", registered.RegisteredBy ?? Guid.Empty, registered.RegisteredRole ?? "DEO", arrival.ArrivedAt,
            time.GetUtcNow(), null, flags, null, cancellationToken, message.Id);
        await db.SaveChangesAsync(cancellationToken);
        await outbox.EnqueueAsync(new OutboxEvent(arrival.SiteId, "MlcChanged", "arrival", arrival.Id.ToString(), new { arrivalId = arrival.Id, mlc.Action, mlc.Status }), cancellationToken);
    }

    private sealed record Registered(bool PossibleMlc, Guid? RegisteredBy, string? RegisteredRole);
}
