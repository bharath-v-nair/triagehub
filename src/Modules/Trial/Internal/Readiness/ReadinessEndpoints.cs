using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Trial.Internal.Practice;

namespace TriageHub.Modules.Trial.Internal.Readiness;

/// <summary>
/// S17 site readiness (ADR 0043): per hospital the four facts, its switch day, and who recorded it ready. As on trial control, a
/// central role reads every site and a write runs in its own short transaction as the system role, after the role check here.
/// </summary>
internal static class ReadinessEndpoints
{
    private static readonly string[] Readers = ["FieldCoordinator", "Coordinator", "PI"];
    private static readonly string[] Deciders = ["FieldCoordinator", "Coordinator"];

    internal sealed record DecisionBody(bool? Ready, string? Note);

    public static void Map(IEndpointRouteBuilder api)
    {
        var readiness = api.MapGroup("/trial/readiness");
        readiness.MapGet("", ReadAsync);
        // Not a device-outbox command: a repeat records the same decision again, and the newest counts.
        readiness.MapPost("/{siteId:guid}", DecideAsync).AllowWithoutIdempotencyKey();
    }

    private static async Task<IResult> ReadAsync(
        RequestSession session, TrialDbContext db, ISiteStaffing staffing, IDeviceStatusReader devices, AuditWriter audit, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsCentral || !Readers.Any(session.InRole))
        {
            return Forbidden();
        }

        var sites = await db.Sites.AsNoTracking().OrderBy(s => s.Code).ToListAsync(cancel);
        var facts = await FactsAsync(db, staffing, devices, time, cancel);
        var periods = (await db.Periods.AsNoTracking().ToListAsync(cancel)).ToLookup(p => p.SiteId);
        var changes = (await db.Changes.AsNoTracking().ToListAsync(cancel)).ToLookup(c => c.SiteId);
        var decisions = (await db.ReadinessDecisions.AsNoTracking().OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id).ToListAsync(cancel)).ToLookup(d => d.SiteId);
        await audit.WriteAsync([new AuditEntry("record.view", "trial.readiness", null, null, null, null)], cancel);
        return TypedResults.Ok(new
        {
            canDecide = Deciders.Any(session.InRole),
            sites = sites.Select(s =>
            {
                var dates = SwitchDates.Of(periods[s.Id], changes[s.Id]);
                return new
                {
                    siteId = s.Id,
                    code = s.Code,
                    name = s.Name,
                    planNow = dates.PlanNow,
                    switchedOn = dates.Actual,
                    facts = facts(s.Id),
                    decision = decisions[s.Id].Select(d => new { d.Ready, d.OpenFacts, d.Note, by = d.DecidedByName, at = d.DecidedAt }).FirstOrDefault(),
                };
            }),
        });
    }

    private static async Task<IResult> DecideAsync(
        Guid siteId, DecisionBody body, RequestSession session, RequestActor actor, IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsCentral || !Deciders.Any(session.InRole))
        {
            return Forbidden();
        }

        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        if (body.Ready is not { } ready || note?.Length > 300)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_decision", "Say ready or not ready, with a note of up to 300 characters");
        }

        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = await ControlEndpoints.SystemAsync(services, actor, cancel);
        if (!await db.Sites.AnyAsync(s => s.Id == siteId, cancel))
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No hospital with this id");
        }

        // The server looks again: the page may be old.
        var facts = await FactsAsync(db, services.GetRequiredService<ISiteStaffing>(), services.GetRequiredService<IDeviceStatusReader>(), time, cancel);
        string[] open = [.. facts(siteId).Where(f => !f.Ok).Select(f => f.Kind)];
        if (ready && open.Length > 0 && note is null)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "facts_open", $"Still open: {string.Join(", ", open)}. Recording ready now needs a note");
        }

        db.ReadinessDecisions.Add(new ReadinessDecision // audited by the insert itself
        {
            Id = ids.NewId(),
            SiteId = siteId,
            Ready = ready,
            OpenFacts = open,
            Note = note,
            DecidedBy = session.StaffId!.Value,
            DecidedByName = session.DisplayName,
            DecidedAt = time.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancel);
        await services.GetRequiredService<RequestTransaction>().CommitAsync(cancel);
        return TypedResults.NoContent();
    }

    private static async Task<Func<Guid, IReadOnlyList<Fact>>> FactsAsync(
        TrialDbContext db, ISiteStaffing staffing, IDeviceStatusReader devices, TimeProvider time, CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        var staff = (await staffing.ListAsync(cancel)).ToLookup(s => s.SiteId);
        var registered = (await devices.ListAsync(cancel)).ToLookup(d => d.SiteId);
        string[] cases = [.. PracticeCases.All.Select(c => c.Id)];
        var passed = await db.PracticeAttempts.AsNoTracking().Where(a => a.Passed && cases.Contains(a.CaseId))
            .GroupBy(a => a.StaffId).Select(g => new { g.Key, Count = g.Select(a => a.CaseId).Distinct().Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancel);
        var since = now - ReadinessFacts.CheckedWithin - TimeSpan.FromDays(30); // an older check reads as none
        var checks = (await db.NetworkChecks.AsNoTracking().Where(c => c.At >= since)
                .Select(c => new LatestCheck(c.DeviceId, c.At, c.Sent, c.Failed, c.P95Ms, c.Passed)).ToListAsync(cancel))
            .GroupBy(c => c.DeviceId).ToDictionary(g => g.Key, g => g.MaxBy(c => c.At)!);
        return site => ReadinessFacts.Of([.. staff[site]], [.. registered[site]], passed, checks, now);
    }

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Site readiness is for the field coordinator, the coordinator and the principal investigator");
}
