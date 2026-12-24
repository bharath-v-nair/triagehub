using System.Text.Json;

namespace TriageHub.BuildingBlocks.Platform;

// Change payloads per audience (ADR 0010, review S4). Outbox payloads are ids, tokens and codes only (N23); what leaves the
// server is read back into these records, so a field that is not declared here never reaches a client.

public sealed record ArrivalRegisteredChange(Guid ArrivalId, Guid? PatientId, string? Token, bool PossibleMlc, bool BroughtDead, bool IsUnknown);

public sealed record TriageRecordedChange(Guid ArrivalId, Guid TriageId, int Seq, string? Zone);

/// <summary><see cref="StubToken"/>: the slip's token of a stub triage that matched no arrival, so the board can name it (LLD §4.5).</summary>
public sealed record TriageAlertChange(Guid ArrivalId, Guid TriageId, string[] Reasons, string? ConfirmedZone, string? ServerZone, string? StubToken);

public sealed record StubMergedChange(Guid ArrivalId, Guid? StubArrivalId, Guid? TriageId, string? Zone);

public sealed record ArrivalSeenChange(Guid ArrivalId, string? Status);

public sealed record DispositionRecordedChange(Guid ArrivalId, string? Kind, string? Zone);

/// <summary>The patient left the ED (ADR 0025): the arrival is closed and leaves the boards.</summary>
public sealed record LeftEdChange(Guid ArrivalId);

/// <summary>A counted call or "still here" (ADR 0026): <see cref="Calls"/> unanswered calls so far; 3 or more is presumed left.</summary>
public sealed record PatientCalledChange(Guid ArrivalId, int Calls, bool PresumedLeft);

public sealed record AssessmentRecordedChange(Guid ArrivalId, Guid AssessmentId, Guid? SupersedesId);

public sealed record TreatmentRecordedChange(Guid ArrivalId, Guid EntryId, Guid? AmendsId);

public sealed record MlcChangedChange(Guid ArrivalId, string? Action, string? Status);

public sealed record ArrivalPatientLinkedChange(Guid ArrivalId, Guid PatientId);

/// <summary>A person ended a sync conflict of this arrival (ADR 0037); the board reloads it.</summary>
public sealed record ConflictResolvedChange(Guid ArrivalId, string? Kind);

public sealed record RetriageDueChange(Guid ArrivalId, DateTimeOffset DueAt, string TimerState, string? Zone);

/// <summary>
/// The waiting-room display's only payload (LLD §4.7, ADR 0016): a token, its public zone (Yellow or Green while waiting
/// for one; null while waiting for triage or with a doctor) and its state (<c>waiting</c>, <c>with_doctor</c>, <c>removed</c>).
/// </summary>
public sealed record DisplayTokenChanged(string Token, string? Zone, string State);

/// <summary>A staff change as sent on the hub and by <c>GET /changes</c>; <see cref="Data"/> is one of the records above, null for an unknown type.</summary>
public sealed record StaffChange(long Version, string Entity, string EntityId, string Type, object? Data);

/// <summary>A display change as sent on the hub and by <c>GET /display/changes</c>: nothing else, no arrival id.</summary>
public sealed record DisplayChange(long Version, string Token, string? Zone, string State);

/// <summary>A committed change-feed row, as the dispatcher hands it to the live hub after commit.</summary>
public sealed record FeedChange(Guid SiteId, long Version, string Type, string Entity, string EntityId, string Payload);

/// <summary>Pushes committed changes to connected screens (the live hub). A throw is retried by the dispatcher.</summary>
public interface IChangePublisher
{
    Task PublishAsync(IReadOnlyList<FeedChange> changes, CancellationToken cancellationToken);
}

public static class Changes
{
    public const string DisplayType = nameof(DisplayTokenChanged);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Every staff change type by its outbox <c>type</c>.</summary>
    public static readonly IReadOnlyDictionary<string, Type> StaffTypes = new Dictionary<string, Type>
    {
        ["ArrivalRegistered"] = typeof(ArrivalRegisteredChange),
        ["TriageRecorded"] = typeof(TriageRecordedChange),
        ["TriageAlert"] = typeof(TriageAlertChange),
        ["StubMerged"] = typeof(StubMergedChange),
        ["ArrivalSeen"] = typeof(ArrivalSeenChange),
        ["DispositionRecorded"] = typeof(DispositionRecordedChange),
        ["LeftEd"] = typeof(LeftEdChange),
        ["PatientCalled"] = typeof(PatientCalledChange),
        ["AssessmentRecorded"] = typeof(AssessmentRecordedChange),
        ["TreatmentRecorded"] = typeof(TreatmentRecordedChange),
        ["MlcChanged"] = typeof(MlcChangedChange),
        ["ArrivalPatientLinked"] = typeof(ArrivalPatientLinkedChange),
        ["RetriageDue"] = typeof(RetriageDueChange),
        ["ConflictResolved"] = typeof(ConflictResolvedChange),
    };

    public static bool IsDisplay(string type) => type == DisplayType;

    /// <summary>The staff view of a feed row; an unknown type keeps its version and entity so the client reloads that arrival.</summary>
    public static StaffChange ToStaff(long version, string type, string entity, string entityId, string payload)
    {
        object? data = null;
        try
        {
            data = StaffTypes.TryGetValue(type, out var dataType) ? JsonSerializer.Deserialize(payload, dataType, Json) : null;
        }
        catch (JsonException)
        {
            // A row that does not read as its type still goes out (data null), so one bad row never blocks catch-up.
        }

        return new(version, entity, entityId, type, data);
    }

    /// <summary>The display view of a feed row: token, zone and state only.</summary>
    public static DisplayChange ToDisplay(long version, string payload)
    {
        var change = JsonSerializer.Deserialize<DisplayTokenChanged>(payload, Json)!;
        return new DisplayChange(version, change.Token, change.Zone, change.State);
    }

    /// <summary>
    /// Where a token shows on the display (ADR 0016). Red has no public queue, so a Red token shows only as with a doctor;
    /// a closed arrival or one awaiting death confirmation leaves the screen; a decided one still in the ED shows as with a doctor
    /// (a death decision leaves the screen) (ADR 0025); anything unexpected shows as waiting for
    /// triage, so a patient is never hidden by a value the display does not know.
    /// </summary>
    public static DisplayTokenChanged ForDisplay(string token, string? status, string? zone) => status switch
    {
        "closed" or "awaiting_death_confirmation" => new(token, null, "removed"),
        "decided" when zone == "black" => new(token, null, "removed"),
        "in_treatment" or "decided" => new(token, null, "with_doctor"),
        _ when zone == "red" => new(token, null, "with_doctor"),
        _ when zone is "yellow" or "green" => new(token, zone, "waiting"),
        _ => new(token, null, "waiting"),
    };
}
