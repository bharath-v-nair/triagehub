using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Integration.Contracts;
using TriageHub.Modules.Registration.Contracts;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// The patient's earlier closed ED visits at this site (ADR 0017 §4, LLD §4.8): TriageHub's own data, matched by patient
/// (so linked unknown-to-known visits count), never by a UHID in the URL. Read-only; nothing here pre-fills a triage.
/// The lookup is an audited record view (ids and counts only); "Open in eHealth" is a link out, fetched by nobody.
/// </summary>
internal static class PreviousVisitEndpoints
{
    public static void Map(IEndpointRouteBuilder api) => api.MapGet("/arrivals/{arrivalId:guid}/previous-visits", ListAsync);

    private static async Task<IResult> ListAsync(
        Guid arrivalId, HttpContext http, TriageDbContext db, ICommandAuthor authors, IArrivals arrivals, IEhealthVisitSummary ehealth, AuditWriter audit,
        CancellationToken cancel)
    {
        if (await DoctorEndpoints.ReadableAsync(arrivalId, http, authors, arrivals, cancel) is { } refused)
        {
            return refused;
        }

        var current = (await arrivals.FindAsync(arrivalId, cancel))!;  // found by ReadableAsync; RLS keeps it in the site
        var earlier = (await arrivals.ListSamePatientAsync(arrivalId, cancel)).Where(a => a.ArrivedAt < current.ArrivedAt).ToDictionary(a => a.Id);
        var ids = earlier.Keys.ToList();
        var dispositions = await db.Dispositions.AsNoTracking().Where(d => ids.Contains(d.ArrivalId)).ToDictionaryAsync(d => d.ArrivalId, cancel);
        var zones = await db.States.AsNoTracking().Where(s => ids.Contains(s.ArrivalId)).ToDictionaryAsync(s => s.ArrivalId, s => s.CurrentZone, cancel);
        var assessments = (await db.Assessments.AsNoTracking().Where(a => ids.Contains(a.ArrivalId)).ToListAsync(cancel)).ToLookup(a => a.ArrivalId);
        var treatments = (await db.Treatments.AsNoTracking().Where(t => ids.Contains(t.ArrivalId)).OrderBy(t => t.GivenAt).ThenBy(t => t.Id).ToListAsync(cancel))
            .ToLookup(t => t.ArrivalId);
        var items = dispositions.Keys.Select(id => earlier[id]).OrderByDescending(a => a.ArrivedAt).Select(a => new
        {
            arrivalId = a.Id,
            a.ArrivedAt,
            zone = zones.GetValueOrDefault(a.Id),
            provisionalDiagnosis = DoctorEndpoints.Latest([.. assessments[a.Id]])?.ProvisionalDiagnosis,
            treatments = treatments[a.Id].Select(t => DoctorEndpoints.Treatment(t, [.. treatments[a.Id].Where(x => x.AmendsId == t.Id).Select(x => x.Id)])),
            disposition = dispositions[a.Id].Kind,
        }).ToList();
        // Medico-legal access log: which earlier visits were shown (ids only).
        await audit.WriteAsync([new AuditEntry("record.view", "triage.previous_visit", arrivalId.ToString(), null, null,
            new JsonObject { ["rows"] = items.Count, ["arrivals"] = new JsonArray([.. items.Select(i => JsonValue.Create(i.arrivalId))]) })], cancel);
        return TypedResults.Ok(new { items, ehealthLink = ehealth.PatientRecordLink(await arrivals.UhidAsync(arrivalId, cancel)) });
    }
}
