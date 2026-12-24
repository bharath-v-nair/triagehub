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

/// <param name="ArrivalId">For <c>linked</c>: the desk's arrival the tablet's triage belongs to.</param>
internal sealed record ResolveConflictRequest(string? Outcome, Guid? ArrivalId, string? Note);

/// <summary>The conflicts of the sync screen (S19, ADR 0037): a person of the site sees both sides and decides.</summary>
internal static class ConflictEndpoints
{
    /// <summary>A triage without a patient belongs to someone who came at most a day before it was sent.</summary>
    private static readonly TimeSpan LinkWindow = TimeSpan.FromDays(1);

    private static readonly string[] Staff = ["DEO", "Nurse", "Doctor"];
    private static readonly string[] Floor = ["Nurse", "Doctor"];
    private static readonly string[] Doctor = ["Doctor"];

    /// <summary>What a person may decide, per kind, and who. A zone is never lowered here: that takes a new triage.</summary>
    private static readonly Dictionary<(string Kind, string Outcome), (string[] Roles, bool NoteRequired)> Outcomes = new()
    {
        [(ZoneConflicts.Kind, "kept_urgent")] = (Floor, false),
        [("second_disposition", "first_stands")] = (Doctor, false),
        [("second_disposition", "second_right")] = (Doctor, true),
        [("stub_merge", "linked")] = (Staff, false),
        [("stub_merge", "no_patient")] = (Floor, true),
    };

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/sync-conflicts", ListAsync);
        // Not a device command: it needs the server's list on the screen, and a repeat answers 409 already_resolved.
        api.MapPost("/sync-conflicts/{id:guid}/resolve", ResolveAsync).AllowWithoutIdempotencyKey();
    }

    private static async Task<IResult> ListAsync(RequestSession session, SyncConflicts conflicts, TriageDbContext db, IArrivals arrivals,
        IStaffDirectory directory, TimeProvider time, CancellationToken cancel)
    {
        if (session.IsCentral || !Staff.Any(session.InRole))
        {
            return Forbidden();
        }

        var site = session.SiteId!.Value;
        var now = time.GetUtcNow();
        var list = await conflicts.ListAsync(site, now.AddDays(-7), cancel);
        var triageIds = list.SelectMany(c => c.Kind switch
        {
            ZoneConflicts.Kind => new[] { Id(c.FirstRef), Id(c.SecondRef) },
            "stub_merge" => [Id(c.SecondRef)],
            _ => [],
        }).ToHashSet();
        var triages = await db.Triages.AsNoTracking().Where(t => triageIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, cancel);
        var arrivalIds = list.Select(c => c.ArrivalId).ToHashSet();
        var dispositions = await db.Dispositions.AsNoTracking().Where(d => arrivalIds.Contains(d.ArrivalId)).ToDictionaryAsync(d => d.ArrivalId, cancel);

        // For a triage without a patient: the arrivals it can belong to. Also those someone else triaged meanwhile, because that is
        // how two triages of one patient meet and the more urgent one is kept.
        var waiting = new List<Guid>();
        if (list.Where(c => c is { Open: true, Kind: "stub_merge" }).Select(c => (DateTimeOffset?)c.CreatedAt).Min() is { } oldest)
        {
            waiting = [.. (await arrivals.ListSinceAsync(site, oldest - LinkWindow, cancel)).Select(a => a.Id)];
        }

        var states = await db.States.AsNoTracking().Where(s => waiting.Contains(s.ArrivalId) || arrivalIds.Contains(s.ArrivalId)).ToDictionaryAsync(s => s.ArrivalId, cancel);
        // While a conflict is open, a third triage can raise the zone: show the one that set it.
        var openZones = list.Where(c => c is { Open: true, Kind: ZoneConflicts.Kind }).Select(c => c.ArrivalId).ToHashSet();
        var others = (await db.Triages.AsNoTracking().Where(t => openZones.Contains(t.ArrivalId) && !triageIds.Contains(t.Id)).ToListAsync(cancel)).ToLookup(t => t.ArrivalId);

        var cards = (await arrivals.ListCardsAsync([.. arrivalIds, .. waiting], cancel)).ToDictionary(c => c.Id);
        var people = await directory.DisplayNamesAsync(site,
            [.. triages.Values.Concat(others.SelectMany(t => t)).Select(t => t.TriagedBy).Concat(dispositions.Values.Select(d => d.DoctorId)).Concat(list.Select(LosingDoctor).OfType<Guid>())
                .Concat(list.Select(c => c.ResolvedBy).OfType<Guid>()).Distinct()], cancel);
        string? Name(Guid? id) => id is { } known ? people.GetValueOrDefault(known) : null;
        object? Side(TriageRecord? t) => t is not null
            ? new { zone = ZoneLowering.BoardZone(t), disposition = (string?)null, at = t.ClinicalAt, receivedAt = (DateTimeOffset?)t.ReceivedAt, by = Name(t.TriagedBy) } : null;
        object? Triage(string reference) => Side(triages.GetValueOrDefault(Id(reference)));
        string? Zone(Guid arrival) => states.GetValueOrDefault(arrival)?.CurrentZone;
        object? Raised(SyncConflict c) => Text(c, "heldZone") == Zone(c.ArrivalId) ? null
            : Side(others[c.ArrivalId].Where(t => t.ReceivedAt >= c.CreatedAt && ZoneLowering.BoardZone(t) == Zone(c.ArrivalId)).MaxBy(t => t.ReceivedAt));
        object? Decision(string? kind, DateTimeOffset at, Guid? by) => new { zone = (string?)null, disposition = kind, at, receivedAt = (DateTimeOffset?)null, by = Name(by) };

        return TypedResults.Ok(new
        {
            items = list.Select(c => new
            {
                c.Id,
                c.Kind,
                arrivalId = cards.ContainsKey(c.ArrivalId) ? c.ArrivalId : (Guid?)null,
                token = cards.GetValueOrDefault(c.ArrivalId)?.Token ?? Text(c, "token"),
                patient = cards.GetValueOrDefault(c.ArrivalId)?.DisplayName,
                c.CreatedAt,
                heldZone = c.Kind != ZoneConflicts.Kind ? null : c.Open ? Zone(c.ArrivalId) : Text(c, "keptZone") ?? Text(c, "heldZone"),
                first = c.Kind switch
                {
                    ZoneConflicts.Kind => Triage(c.FirstRef),
                    "second_disposition" when dispositions.TryGetValue(c.ArrivalId, out var d) => Decision(d.Kind, d.At, d.DoctorId),
                    _ => null,
                },
                second = c.Kind == "second_disposition" ? Decision(Text(c, "kind"), c.Payload.GetProperty("at").GetDateTimeOffset(), LosingDoctor(c)) : Triage(c.SecondRef),
                third = openZones.Contains(c.ArrivalId) && c.Kind == ZoneConflicts.Kind && c.Open ? Raised(c) : null,
                choices = c.Open ? Outcomes.Where(o => o.Key.Kind == c.Kind && o.Value.Roles.Any(session.InRole)).Select(o => o.Key.Outcome) : [],
                c.Outcome,
                c.Note,
                c.ResolvedAt,
                resolvedBy = Name(c.ResolvedBy),
            }),
            waiting = waiting.Where(cards.ContainsKey).Select(id => cards[id]).OrderBy(a => Zone(a.Id) is not null).ThenByDescending(a => a.ArrivedAt)
                .Select(a => new { arrivalId = a.Id, a.Token, patient = a.DisplayName, a.AgeYears, a.Sex, a.ArrivedAt, zone = Zone(a.Id) }),
        });
    }

    private static async Task<IResult> ResolveAsync(Guid id, ResolveConflictRequest body, RequestSession session, SyncConflicts conflicts, StubMerge merge, TriageDbContext db,
        IArrivals arrivals, RequestTransaction transaction, AuditWriter audit, Outbox outbox, CancellationToken cancel)
    {
        if (session.IsCentral || !Staff.Any(session.InRole))
        {
            return Forbidden();
        }

        var site = session.SiteId!.Value;
        if (await conflicts.LockAsync(site, id, cancel) is not { } conflict)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No conflict with this id");
        }

        if (!conflict.Open)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "already_resolved", "Someone has already resolved this");
        }

        if (!Outcomes.TryGetValue((conflict.Kind, body.Outcome ?? ""), out var rule))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_outcome", "This conflict cannot end that way");
        }

        if (!rule.Roles.Any(session.InRole))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", $"Only a {string.Join(" or a ", rule.Roles).ToLowerInvariant()} can decide this");
        }

        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        if (note?.Length > 300 || (rule.NoteRequired && note is null))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "note_required", "Write a note of up to 300 characters");
        }

        if (body.Outcome == "linked")
        {
            if (body.ArrivalId is not { } arrivalId || await arrivals.FindAsync(arrivalId, cancel) is not { } arrival || arrival.ArrivedAt < conflict.CreatedAt - LinkWindow)
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "arrival_required", "Choose the patient this triage belongs to");
            }

            await merge.IntoAsync(transaction, arrival, conflict.Id, Id(conflict.SecondRef), session.StaffId, cancel);
        }
        else
        {
            var kept = conflict.Kind == ZoneConflicts.Kind
                ? await db.States.AsNoTracking().Where(s => s.ArrivalId == conflict.ArrivalId).Select(s => s.CurrentZone).FirstOrDefaultAsync(cancel) : null;
            await conflicts.ResolveAsync(conflict.Id, session.StaffId, body.Outcome!, note, kept is null ? null : new { keptZone = kept }, cancel);
            await outbox.EnqueueAsync(new OutboxEvent(site, "ConflictResolved", "arrival", conflict.ArrivalId.ToString(), new { arrivalId = conflict.ArrivalId, kind = conflict.Kind }), cancel);
        }

        // The note stays out: it is free text, and the audit log keeps codes only.
        await audit.WriteAsync([new AuditEntry("sync_conflict.resolved", "platform.sync_conflict", id.ToString(), site, null,
            new JsonObject { ["kind"] = conflict.Kind, ["outcome"] = body.Outcome, ["arrivalId"] = (body.ArrivalId ?? conflict.ArrivalId).ToString() })], cancel);
        return TypedResults.NoContent();
    }

    private static Guid Id(string reference) => Guid.TryParse(reference, out var id) ? id : Guid.Empty;

    private static string? Text(SyncConflict c, string name) => c.Payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Guid? LosingDoctor(SyncConflict c) => Text(c, "doctorId") is { } id ? Id(id) : null;

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Sync conflicts are for the staff of the hospital");
}
