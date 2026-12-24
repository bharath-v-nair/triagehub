using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Triage.Internal;

internal sealed record RecordTriageRequest(
    DateTimeOffset? PerformedAt, Guid? RuleVersionId, JsonElement? Inputs, string? SuggestedZone, string[]? FiredRules, string? ConfirmedZone,
    string? OverrideReason, Guid? DraftAuthorId, string? StubToken, string? Remark = null, string? OverrideReasonCode = null, string? OverrideNote = null,
    DateTimeOffset? DataAsOf = null);

/// <summary>Recording a triage or re-triage (LLD §4.2): append-only, re-evaluated by the server, never rejected for its content.</summary>
internal static class TriageEndpoints
{
    internal static readonly string[] ClinicalRoles = ["Nurse", "Doctor"];

    /// <summary>The role a triage is recorded in (ADR 0022 §2): a staff member who holds both is recorded as the doctor, as "doctor seen" is.</summary>
    internal static string TriagerRole(CommandAuthor author) => author.InRole("Doctor") ? "Doctor" : "Nurse";
    private static readonly string[] Suggestions = ["red", "yellow", "green", "incomplete"];
    private static readonly string[] Zones = ["red", "yellow", "green"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/arrivals/{arrivalId:guid}/triages", RecordAsync);
        DispositionEndpoints.Map(api);
        LwbsEndpoints.Map(api);
        ConflictEndpoints.Map(api);
        DoctorEndpoints.Map(api);
        ArrivalDetailEndpoints.Map(api);
    }

    private static async Task<IResult> RecordAsync(
        Guid arrivalId, RecordTriageRequest body, HttpContext http, TriageDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        IArrivals arrivals, IRuleVersions versions, IRuleEvaluator evaluator, TimeProvider time, IIdGenerator ids, Outbox outbox, SyncConflicts conflicts,
        RequestSession session, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(ClinicalRoles))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only the nurse and the doctor record a triage");
        }

        if (body is not { PerformedAt: { } performedAt, RuleVersionId: { } ruleVersionId, Inputs: { ValueKind: JsonValueKind.Object } inputs }
            || !Suggestions.Contains(body.SuggestedZone) || !Zones.Contains(body.ConfirmedZone))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "performedAt, ruleVersionId, inputs and the zones are required");
        }

        var now = time.GetUtcNow();
        var flags = new List<string>();
        var clinicalAt = ClinicalTime.Resolve(performedAt, http.Request.Headers[ClinicalTime.DeviceTimeHeader], now, flags);

        // A tablet that did not know the arrival sends its own stub id and the slip's token; it joins the desk's arrival (ADR 0015 B4).
        Guid? stubId = null;
        var arrival = await arrivals.FindAsync(arrivalId, cancel);
        if (arrival is null && !string.IsNullOrWhiteSpace(body.StubToken))
        {
            stubId = arrivalId;
            arrival = await arrivals.FindByTokenAsync(body.StubToken.Trim(), clinicalAt, cancel);
            if (arrival is null)
            {
                flags.Add("stub_unmatched");
            }
        }
        else if (arrival is null)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        var targetId = arrival?.Id ?? arrivalId;
        await LockAsync(transaction, targetId, cancel);

        var inputsJson = inputs.GetRawText();
        var verdict = await ServerEvaluation.EvaluateAsync(versions, evaluator, author.SiteId, ruleVersionId, clinicalAt, inputsJson, flags, cancel);
        if (!inputs.TryGetProperty("temperatureC", out var temperature) || temperature.ValueKind != JsonValueKind.Number)
        {
            if (!inputs.TryGetProperty("temperatureNotMeasured", out var notMeasured) || notMeasured.ValueKind != JsonValueKind.True)
            {
                flags.Add("temperature_missing");
            }
        }

        // Lowering needs a reason code; only a Doctor lowers Red (ADR 0023). Raising needs none.
        var role = TriagerRole(author);
        var (reasonCode, reasonNote) = ZoneLowering.Decide(
            body.SuggestedZone!, body.ConfirmedZone!, role, body.OverrideReasonCode, body.OverrideNote, body.OverrideReason, flags);

        // A re-triage remark (ADR 0020 §5) is plain text that drives no rule; one over 280 characters is kept whole and flagged.
        var remark = string.IsNullOrWhiteSpace(body.Remark) ? null : body.Remark.Trim();
        if (remark?.Length > 280)
        {
            flags.Add("remark_too_long");
        }

        // A re-triage of a decided patient still in the ED is normal (a boarder is observed); one after a death decision or after the patient
        // left the ED is kept and raises the alert (ADR 0025 §7).
        var finished = await FinishedAsync(db, targetId, cancel);
        if (finished)
        {
            flags.Add("after_disposition");
        }

        var mismatch = verdict.Zone != body.SuggestedZone;
        var moreUrgent = MoreUrgent(verdict.Zone, body.ConfirmedZone!);
        var triage = new TriageRecord
        {
            Id = ids.NewId(),
            ArrivalId = targetId,
            SiteId = author.SiteId,
            Seq = await db.Triages.Where(t => t.ArrivalId == targetId).Select(t => (int?)t.Seq).MaxAsync(cancel) + 1 ?? 1,
            PerformedAt = performedAt,
            ClinicalAt = clinicalAt,
            ReceivedAt = now,
            TriagedBy = author.StaffId,
            TriagedByRole = role,
            EditorId = body.DraftAuthorId,
            RuleVersionId = ruleVersionId,
            Inputs = inputsJson,
            ValidationFlags = [.. flags],
            SuggestedZone = body.SuggestedZone!,
            FiredRules = JsonSerializer.Serialize(body.FiredRules ?? []),
            ConfirmedZone = body.ConfirmedZone!,
            OverrideReason = body.OverrideReason,
            OverrideReasonCode = reasonCode,
            OverrideNote = reasonNote,
            ServerZone = verdict.Zone,
            ServerRuleVersionId = verdict.RuleVersionId,
            ServerResult = verdict.ResultJson,
            MismatchFlag = mismatch,
            Offline = now - clinicalAt > TimeSpan.FromMinutes(2),
            StubArrivalId = stubId,
            DeviceId = session.DeviceId,
            Remark = remark,
            Signature = author.Signature,
        };
        if (arrival is not null)
        {
            triage.RetriageDueAt = DueAt(triage, verdict.Zone, verdict.RetriageMinutes);
        }

        var hold = false;
        if (arrival is not null && !finished)
        {
            // The device's clock error is in both times, so the same correction applies to both.
            // A device in contact sends no dataAsOf. A triage on a slip had no patient on the screen, so it knew of no other triage.
            DateTimeOffset? knownAt = stubId is not null ? null
                : body.DataAsOf is { } asOf && asOf < performedAt ? asOf + (clinicalAt - performedAt) : clinicalAt;
            (hold, var open) = await ZoneConflicts.HoldAsync(db, conflicts, triage, triage.Offline || body.DataAsOf is not null || stubId is not null, knownAt, cancel);
            if (open)
            {
                flags.Add(ZoneConflicts.Kind);
                triage.ValidationFlags = [.. flags];
            }

            await ApplyAsync(db, arrival, triage, cancel, hold);
        }

        db.Triages.Add(triage);

        await db.SaveChangesAsync(cancel);

        var site = author.SiteId;
        await outbox.EnqueueAsync(new OutboxEvent(site, "TriageRecorded", "arrival", targetId.ToString(),
            new { arrivalId = targetId, triageId = triage.Id, triage.Seq, zone = hold ? (await db.States.FirstAsync(s => s.ArrivalId == targetId, cancel)).CurrentZone : ZoneLowering.BoardZone(triage) }), cancel);
        if (arrival is not null)
        {
            await DisplayEndpoints.EnqueueAsync(outbox, db, arrival, cancel);
        }

        var reasons = AlertReasons(mismatch, verdict.Zone, triage.ConfirmedZone, flags);
        if (reasons.Length > 0)
        {
            // Pushed to the board at once (review S11); the nurse's zone stands until a clinician acts.
            await outbox.EnqueueAsync(new OutboxEvent(site, "TriageAlert", "arrival", targetId.ToString(),
                new { arrivalId = targetId, triageId = triage.Id, reasons, confirmedZone = triage.ConfirmedZone, serverZone = verdict.Zone, stubToken = arrival is null ? body.StubToken?.Trim() : null }), cancel);
        }

        if (stubId is { } stub && arrival is not null)
        {
            await outbox.EnqueueAsync(new OutboxEvent(site, "StubMerged", "arrival", targetId.ToString(), new { arrivalId = targetId, stubArrivalId = stub, triageId = triage.Id }), cancel);
        }
        else if (stubId is { } unmatched)
        {
            await conflicts.RecordAsync(site, unmatched, "stub_merge", body.StubToken!.Trim(), triage.Id.ToString(), new { triageId = triage.Id, token = body.StubToken.Trim(), zone = ZoneLowering.BoardZone(triage) }, cancel);
        }

        return TypedResults.Created($"/api/v1/arrivals/{targetId}/triages/{triage.Id}", new
        {
            triageId = triage.Id,
            arrivalId = targetId,
            seq = triage.Seq,
            performedAt,
            clinicalAt,
            triagedBy = triage.TriagedBy,
            triagedByRole = triage.TriagedByRole,
            suggestedZone = triage.SuggestedZone,
            confirmedZone = triage.ConfirmedZone,
            boardZone = ZoneLowering.BoardZone(triage),
            overrideReasonCode = triage.OverrideReasonCode,
            serverZone = verdict.Zone,
            serverRuleVersionId = verdict.RuleVersionId,
            mismatch,
            moreUrgent,
            offline = triage.Offline,
            validationFlags = triage.ValidationFlags,
            firedRules = body.FiredRules ?? [],
            inputs,
        });
    }

    /// <summary>The latest triage by clinical time sets the zone and the next due time; an older one arriving late changes nothing.</summary>
    /// <param name="hold">A zone conflict (ADR 0037): the more urgent zone and the earlier due time stay, whichever triage is the latest.</param>
    internal static async Task ApplyAsync(TriageDbContext db, ArrivalRef arrival, TriageRecord triage, CancellationToken cancel, bool hold = false)
    {
        var state = await StateAsync(db, arrival, cancel);
        var older = state.CurrentZoneAt is { } latest && triage.ClinicalAt < latest;
        if (older && !hold)
        {
            return;
        }

        // A Nurse's lowering of Red keeps the board Red (ADR 0023); every other triage sets the confirmed zone.
        var zone = ZoneLowering.BoardZone(triage);
        var due = triage.RetriageDueAt;
        state.NextRetriageDueAt = hold && state.NextRetriageDueAt < due ? state.NextRetriageDueAt : due;
        state.CurrentZone = hold && state.CurrentZone is { } held ? ZoneConflicts.MoreUrgent(held, zone) : zone;
        if (older)
        {
            return;
        }

        state.CurrentZoneAt = triage.ClinicalAt;
        state.LatestTriageId = triage.Id;
        // A triage means the patient is here: unanswered calls no longer count (ADR 0026 §4).
        LwbsEndpoints.Present(state, triage.PerformedAt);
        using var document = JsonDocument.Parse(triage.Inputs);
        var inputs = document.RootElement;
        state.IsPregnant = inputs.TryGetProperty("pregnancy", out var pregnancy) && pregnancy.ValueKind == JsonValueKind.String && pregnancy.GetString() == "pregnant";
        state.HasDrugAllergy = inputs.TryGetProperty("drugAllergy", out var allergy) && allergy.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(allergy.GetString());
        if (state.Stage == "registered")
        {
            state.Stage = "triaged";
        }
    }

    /// <summary>
    /// When the next triage is due after this one. A more urgent server zone never changes the zone, but brings the next re-triage forward;
    /// with no server result, the shortest interval (fail safe).
    /// </summary>
    internal static DateTimeOffset DueAt(TriageRecord triage, string? serverZone, IReadOnlyDictionary<string, int> minutes)
    {
        var zone = ZoneLowering.BoardZone(triage);
        var interval = serverZone is null ? minutes.Values.DefaultIfEmpty(15).Min()
            : minutes.GetValueOrDefault(ServerEvaluation.Rank(serverZone) > ServerEvaluation.Rank(zone) && serverZone != "incomplete" ? serverZone : zone, 15);
        return triage.ClinicalAt.AddMinutes(interval);
    }

    private static readonly string[] AlertFlags = ["stale_rule_version", "unknown_rule_version", "no_rule_version_in_effect", "server_evaluation_failed", "stub_unmatched", "after_disposition", ZoneLowering.RedLoweredWithoutDoctor, ZoneConflicts.Kind];

    /// <summary>Server zone Red or Yellow and above the confirmed zone, also after a nurse's override (LLD §4.2).</summary>
    internal static bool MoreUrgent(string? serverZone, string confirmedZone) =>
        serverZone is "red" or "yellow" && ServerEvaluation.Rank(serverZone) > ServerEvaluation.Rank(confirmedZone);

    /// <summary>A <c>TriageAlert</c>'s reasons; one rule for the change and for the board's reload (ADR 0018). Empty: no alert.</summary>
    internal static string[] AlertReasons(bool mismatch, string? serverZone, string confirmedZone, IEnumerable<string> flags) =>
        [.. (mismatch ? new[] { "mismatch" } : []).Concat(MoreUrgent(serverZone, confirmedZone) ? ["more_urgent"] : []).Concat(flags.Intersect(AlertFlags))];

    /// <summary>
    /// The visit is over for the clinical record: a death decision (Black, ADR 0015 B10) or the patient left the ED (ADR 0025). A triage then is
    /// kept and flagged but changes no zone or timer; before that, a decided patient is still in the ED and a triage applies as usual.
    /// </summary>
    internal static async Task<bool> FinishedAsync(TriageDbContext db, Guid arrivalId, CancellationToken cancel) =>
        await db.Dispositions.AnyAsync(d => d.ArrivalId == arrivalId && (d.Kind == "died_in_ed" || d.Kind == "brought_dead"), cancel)
        || await db.Exits.AnyAsync(e => e.ArrivalId == arrivalId, cancel);

    /// <summary>The arrival's state row, made on first use: waiting, or awaiting a doctor when the desk flagged brought dead (ADR 0015 B10).</summary>
    internal static async Task<ArrivalState> StateAsync(TriageDbContext db, ArrivalRef arrival, CancellationToken cancel)
    {
        if (await db.States.FirstOrDefaultAsync(s => s.ArrivalId == arrival.Id, cancel) is { } state)
        {
            return state;
        }

        state = new ArrivalState
        {
            ArrivalId = arrival.Id,
            SiteId = arrival.SiteId,
            Stage = "registered",
            Status = arrival.BroughtDeadFlag ? "awaiting_death_confirmation" : "waiting",
        };
        db.States.Add(state);
        return state;
    }

    /// <summary>Serialises commands for one arrival (sequence numbers, the one-time disposition) until the request commits.</summary>
    internal static async Task LockAsync(RequestTransaction transaction, Guid arrivalId, CancellationToken cancel)
    {
        await using var command = transaction.CreateCommand("select pg_advisory_xact_lock(hashtextextended($1, 0))", arrivalId.ToString());
        await command.ExecuteNonQueryAsync(cancel);
    }
}
