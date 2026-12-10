using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Integration.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// The full patient view (S5, LLD §4.8, ADR 0017): the arrival and its patient (Registration contract), every triage, the
/// doctor's notes, MLC and disposition, with the arrival version as ETag. Lives in Triage, which owns the clinical record,
/// as <c>GET /board/retriage</c> does. Fail safe: every triage is returned, in clinical-time order; no zone stays null, never a lower zone.
/// </summary>
internal static class ArrivalDetailEndpoints
{
    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/arrivals/{arrivalId:guid}", DetailAsync);

    private static async Task<IResult> DetailAsync(
        Guid arrivalId, HttpContext http, TriageDbContext db, ICommandAuthor authors, IArrivals arrivals, IEhealthVisitSummary ehealth, AuditWriter audit,
        IStaffDirectory staff, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole(TriageEndpoints.ClinicalRoles))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Clinical staff only");
        }

        // RLS hides another site's arrival: 404.
        if (await arrivals.FindAsync(arrivalId, cancel) is not { } arrival || (await arrivals.ListCardsAsync([arrivalId], cancel)).SingleOrDefault() is not { } card)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "Arrival not found");
        }

        var state = await db.States.AsNoTracking().FirstOrDefaultAsync(s => s.ArrivalId == arrivalId, cancel);
        var triages = await db.Triages.AsNoTracking().Where(t => t.ArrivalId == arrivalId).OrderBy(t => t.ClinicalAt).ThenBy(t => t.Seq).ToListAsync(cancel);
        var assessments = await db.Assessments.AsNoTracking().Where(a => a.ArrivalId == arrivalId).OrderByDescending(a => a.PerformedAt).ThenByDescending(a => a.Id).ToListAsync(cancel);
        var treatments = await db.Treatments.AsNoTracking().Where(t => t.ArrivalId == arrivalId).OrderBy(t => t.GivenAt).ThenBy(t => t.Id).ToListAsync(cancel);
        var mlc = await db.MlcEvents.AsNoTracking().Where(m => m.ArrivalId == arrivalId).OrderBy(m => m.ReceivedAt).ThenBy(m => m.Id).ToListAsync(cancel);
        var decision = await db.Dispositions.AsNoTracking().Where(d => d.ArrivalId == arrivalId).Select(d => new { d.Kind, d.At }).FirstOrDefaultAsync(cancel);
        var exit = await db.Exits.AsNoTracking().Where(e => e.ArrivalId == arrivalId).Select(e => new { e.At, e.Kind }).FirstOrDefaultAsync(cancel);
        var notCallable = await LwbsEndpoints.NotCallableAsync(db, arrival, state, cancel);
        var uhid = await arrivals.UhidAsync(arrivalId, cancel);
        var triagers = await staff.DisplayNamesAsync(author.SiteId, [.. triages.Select(t => t.TriagedBy).Distinct()], cancel);

        var superseded = assessments.Where(a => a.SupersedesId is not null).Select(a => a.SupersedesId!.Value).ToHashSet();
        var amendedBy = treatments.Where(t => t.AmendsId is not null).ToLookup(t => t.AmendsId!.Value, t => t.Id);
        await audit.WriteAsync([new AuditEntry("record.view", "registration.arrival", arrivalId.ToString(), null, null, new JsonObject { ["rows"] = triages.Count })], cancel);

        http.Response.Headers.ETag = $"\"{card.Version}\"";
        return TypedResults.Ok(new
        {
            arrivalId,
            patientId = card.PatientId,
            patientLabel = card.DisplayName,
            token = card.Token,
            arrivedAt = card.ArrivedAt,
            status = state?.Status ?? (arrival.BroughtDeadFlag ? "awaiting_death_confirmation" : "waiting"),
            currentZone = state?.CurrentZone,
            nextRetriageDueAt = state?.NextRetriageDueAt,
            version = card.Version,
            patient = new { patientId = card.PatientId, uhid, name = card.DisplayName, sex = card.Sex, ageYears = card.AgeYears, source = "local", masked = false },
            triages = triages.Select(t => Triage(t, triagers.GetValueOrDefault(t.TriagedBy))),
            firstDoctorAt = state?.FirstDoctorAt,
            responsibleDoctorId = state?.ResponsibleDoctorId,
            flags = new
            {
                pregnant = state?.IsPregnant ?? false,
                drugAllergy = state?.HasDrugAllergy ?? false,
                mlc = state?.MlcStatus ?? "none",
                unknownPatient = card.IsUnknown,
                uhidPending = uhid is null,
            },
            assessments = assessments.Select(a => DoctorEndpoints.Assessment(a, superseded.Contains(a.Id))),
            treatments = treatments.Select(t => DoctorEndpoints.Treatment(t, [.. amendedBy[t.Id]])),
            mlcEvents = mlc.Select(MlcEndpoints.Event),
            disposition = decision?.Kind,
            // ADR 0025: the decision's time starts the boarding clock; Left ED ends the visit.
            decidedAt = decision?.At,
            leftEdAt = exit?.At,
            // ADR 0026: lwbs = left without being seen (no disposition); after_decision otherwise.
            leftEdKind = exit?.Kind,
            calls = new
            {
                unanswered = state?.UnansweredCalls ?? 0,
                lastCalledAt = state?.LastCalledAt,
                // Only a prompt for someone who can still act on it: never for a doctor-seen, decided, Red or closed patient.
                presumedLeft = notCallable is null && LwbsEndpoints.PresumedLeft(state?.UnansweredCalls ?? 0),
                callable = notCallable is null && state?.LatestTriageId is not null,
            },
            ehealthLink = ehealth.PatientRecordLink(uhid),
        });
    }

    private static object Triage(TriageRecord t, string? triagedByName) => new
    {
        triageId = t.Id,
        seq = t.Seq,
        performedAt = t.PerformedAt,
        clinicalAt = t.ClinicalAt,
        triagedBy = t.TriagedBy,
        triagedByRole = t.TriagedByRole,
        triagedByName,
        suggestedZone = t.SuggestedZone,
        confirmedZone = t.ConfirmedZone,
        boardZone = ZoneLowering.BoardZone(t),
        overrideReasonCode = t.OverrideReasonCode,
        arrivalId = t.ArrivalId,
        serverZone = t.ServerZone,
        serverRuleVersionId = t.ServerRuleVersionId,
        mismatch = t.MismatchFlag,
        moreUrgent = TriageEndpoints.MoreUrgent(t.ServerZone, t.ConfirmedZone),
        validationFlags = t.ValidationFlags,
        offline = t.Offline,
        remark = t.Remark,
        firedRules = JsonNode.Parse(t.FiredRules),
        inputs = JsonNode.Parse(t.Inputs),
    };
}
