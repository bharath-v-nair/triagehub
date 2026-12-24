using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Trial.Internal;

/// <summary>
/// S11 trial control (ADR 0034): per site the locked plan, the plan now and the actual switch day, and the changes with
/// their reason and second person. A central scope reads every site but writes nothing (ADR 0006), so a write runs in its
/// own short transaction as the system role, after the role check here.
/// </summary>
internal static class ControlEndpoints
{
    private static readonly string[] Readers = ["PI", "Coordinator", "FieldCoordinator", "Biostatistician"];
    private static readonly string[] Deciders = ["PI", "Coordinator"];
    private static readonly string[] Reasons =
        ["as_planned", "site_not_ready", "training_incomplete", "staff_shortage", "technical_problem", "approval_delay", "date_correction", "other"];

    private static readonly TimeSpan Ist = new(5, 30, 0);

    internal sealed record ChangeBody(Guid SiteId, string? Kind, DateOnly? Date, string? Reason, string? Note);

    /// <param name="Decision">approve, reject, or withdraw (by the person who asked).</param>
    internal sealed record DecisionBody(string? Decision);

    public static void Map(IEndpointRouteBuilder api)
    {
        var control = api.MapGroup("/trial");
        control.MapGet("/control", ControlAsync);
        // Not device-outbox commands: one pending change per site and kind, and one decision per change, make a repeat harmless.
        control.MapPost("/changes", RequestAsync).AllowWithoutIdempotencyKey();
        control.MapPost("/changes/{id:guid}/decision", DecideAsync).AllowWithoutIdempotencyKey();
    }

    private static async Task<IResult> ControlAsync(RequestSession session, TrialDbContext db, AuditWriter audit, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsCentral || !Readers.Any(session.InRole))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Trial control is for the study team");
        }

        var today = Today(time);
        var sites = await db.Sites.AsNoTracking().OrderBy(s => s.Code).ToListAsync(cancel);
        var periods = (await db.Periods.AsNoTracking().ToListAsync(cancel)).ToLookup(p => p.SiteId);
        var changes = await db.Changes.AsNoTracking().OrderByDescending(c => c.RequestedAt).ThenByDescending(c => c.Id).ToListAsync(cancel);
        await audit.WriteAsync([new AuditEntry("record.view", "trial.control", null, null, null, null)], cancel);
        return TypedResults.Ok(new
        {
            today,
            canChange = Deciders.Any(session.InRole),
            sites = sites.Select(s =>
            {
                var dates = SwitchDates.Of(periods[s.Id], changes.Where(c => c.SiteId == s.Id));
                return new
                {
                    siteId = s.Id,
                    code = s.Code,
                    name = s.Name,
                    lockedPlan = dates.Locked,
                    planNow = dates.PlanNow,
                    switchedOn = dates.Actual,
                    state = dates.State(today),
                    daysFromPlan = dates.DaysFromPlan(today),
                };
            }),
            changes = changes.Select(c => new
            {
                id = c.Id,
                siteId = c.SiteId,
                kind = c.Kind,
                fromDate = c.FromDate,
                toDate = c.ToDate,
                reason = c.ReasonCode,
                note = c.Note,
                requestedBy = c.RequestedByName,
                requestedAt = c.RequestedAt,
                status = c.Status,
                decidedBy = c.DecidedByName,
                decidedAt = c.DecidedAt,
                mine = c.RequestedBy == session.StaffId,
            }),
        });
    }

    private static async Task<IResult> RequestAsync(
        ChangeBody body, RequestSession session, RequestActor actor, IServiceScopeFactory scopes, IIdGenerator ids, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsCentral || !Deciders.Any(session.InRole))
        {
            return Forbidden();
        }

        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        var today = Today(time);
        if (body.Kind is not (ScheduleChange.Plan or ScheduleChange.Actual) || !Reasons.Contains(body.Reason) || note?.Length > 300 || (body.Reason == "other" && note is null))
        {
            return Invalid("A change needs a kind, a reason from the list, and a note of up to 300 characters when the reason is other");
        }

        if (body.Date is not { } date)
        {
            return Invalid("A change needs a date");
        }

        if (body.Kind == ScheduleChange.Plan ? date <= today || body.Reason == "as_planned" : date > today)
        {
            return Invalid(body.Kind == ScheduleChange.Plan ? "A new planned date is after today, with a reason for the move" : "A switch that happened is dated today or earlier");
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = await SystemAsync(scope.ServiceProvider, actor, cancel);
        var site = await db.Sites.AsNoTracking().SingleOrDefaultAsync(s => s.Id == body.SiteId, cancel);
        var periods = await db.Periods.AsNoTracking().Where(p => p.SiteId == body.SiteId).ToListAsync(cancel);
        var dates = SwitchDates.Of(periods, await db.Changes.AsNoTracking().Where(c => c.SiteId == body.SiteId).ToListAsync(cancel));
        if (site is null || dates.Locked is null)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No site with a planned switch and this id");
        }

        if (date < periods.Min(p => p.PlannedStartsOn) || date > periods.Max(p => p.PlannedEndsOn))
        {
            return Invalid("The date is outside the trial period of this site");
        }

        if (body.Kind == ScheduleChange.Plan && dates.Actual is not null)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "already_switched", "This site has switched, so its plan can no longer move");
        }

        var from = body.Kind == ScheduleChange.Plan ? dates.PlanNow : dates.Actual;
        if (from == date)
        {
            return Invalid("This is the date already in force");
        }

        var change = new ScheduleChange
        {
            Id = ids.NewId(),
            SiteId = body.SiteId,
            Kind = body.Kind,
            FromDate = from,
            ToDate = date,
            ReasonCode = body.Reason!,
            Note = note,
            RequestedBy = session.StaffId!.Value,
            RequestedByName = session.DisplayName,
            RequestedAt = time.GetUtcNow(),
            Status = ScheduleChange.Pending,
        };
        db.Changes.Add(change); // audited by the insert itself
        try
        {
            await db.SaveChangesAsync(cancel);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Problems.Result(StatusCodes.Status409Conflict, "already_pending", "A change for this site already waits for a second person");
        }

        await scope.ServiceProvider.GetRequiredService<RequestTransaction>().CommitAsync(cancel);
        return TypedResults.Created($"/api/v1/trial/changes/{change.Id}", new { id = change.Id, status = change.Status });
    }

    private static async Task<IResult> DecideAsync(
        Guid id, DecisionBody body, RequestSession session, RequestActor actor, IServiceScopeFactory scopes, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsCentral || !Deciders.Any(session.InRole))
        {
            return Forbidden();
        }

        if (body.Decision switch { "approve" => ScheduleChange.Approved, "reject" => "rejected", "withdraw" => "withdrawn", _ => null } is not { } status)
        {
            return Invalid("A decision is approve, reject or withdraw");
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = await SystemAsync(scope.ServiceProvider, actor, cancel);
        // Decisions run one at a time: two on one change, or a plan move beside the actual switch of the same site, each see
        // what the other decided. They are rare, so one lock for all sites costs nothing.
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('trial.schedule_change', 0))", cancel);
        var change = await db.Changes.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancel);
        if (change is null)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No change with this id");
        }

        var own = change.RequestedBy == session.StaffId;
        if (own != (status == "withdrawn"))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "second_person", own ? "Another person approves or rejects your change" : "Only the person who asked withdraws a change");
        }

        if (change.Status != ScheduleChange.Pending)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "already_decided", "This change was already decided");
        }

        // A plan that waited until its own new date has nothing left to approve.
        if (status == ScheduleChange.Approved && change.Kind == ScheduleChange.Plan && change.ToDate <= Today(time))
        {
            return Problems.Result(StatusCodes.Status409Conflict, "date_passed", "The new date has passed. Reject this change and record the actual switch");
        }

        if (status == ScheduleChange.Approved && change.Kind == ScheduleChange.Plan
            && await db.Changes.AnyAsync(c => c.SiteId == change.SiteId && c.Kind == ScheduleChange.Actual && c.Status == ScheduleChange.Approved, cancel))
        {
            return Problems.Result(StatusCodes.Status409Conflict, "already_switched", "This site has switched, so its plan can no longer move");
        }

        await db.Changes.Where(c => c.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.Status, status)
            .SetProperty(c => c.DecidedBy, session.StaffId)
            .SetProperty(c => c.DecidedByName, session.DisplayName)
            .SetProperty(c => c.DecidedAt, time.GetUtcNow()), cancel);
        await AuditAsync(scope.ServiceProvider, "trial.change_decided", change, status, cancel);
        await scope.ServiceProvider.GetRequiredService<RequestTransaction>().CommitAsync(cancel);
        return TypedResults.Ok(new { id, status });
    }

    internal static async Task<TrialDbContext> SystemAsync(IServiceProvider services, RequestActor actor, CancellationToken cancel)
    {
        await services.GetRequiredService<RequestTransaction>().BeginSystemAsync(cancel);
        services.GetRequiredService<RequestActor>().Set(actor.StaffId!.Value, actor.Role ?? "", actor.DeviceId);
        return services.GetRequiredService<TrialDbContext>();
    }

    /// <summary>The note stays out: it is free text, and the audit log keeps codes only.</summary>
    private static Task AuditAsync(IServiceProvider services, string action, ScheduleChange change, string status, CancellationToken cancel) =>
        services.GetRequiredService<AuditWriter>().WriteAsync(
            [new AuditEntry(action, "trial.schedule_change", change.Id.ToString(), change.SiteId,
                new JsonObject { ["date"] = change.FromDate?.ToString("O") },
                new JsonObject { ["kind"] = change.Kind, ["date"] = change.ToDate.ToString("O"), ["reason"] = change.ReasonCode, ["status"] = status })], cancel);

    private static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetUtcNow().ToOffset(Ist).DateTime);

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The coordinator or the principal investigator changes the schedule");

    private static IResult Invalid(string title) => Problems.Result(StatusCodes.Status400BadRequest, "invalid_change", title);
}

/// <summary>A site's three switch dates, never mixed: the locked plan, the plan after approved moves, and the actual day.</summary>
internal sealed record SwitchDates(DateOnly? Locked, DateOnly? PlanNow, DateOnly? Actual, DateOnly? TransitionFrom)
{
    public static SwitchDates Of(IEnumerable<SiteModePeriod> periods, IEnumerable<ScheduleChange> changes)
    {
        var plan = periods.OrderBy(p => p.PlannedStartsOn).ToList();
        var locked = plan.FirstOrDefault(p => p.PlannedMode == "triagehub")?.PlannedStartsOn;
        var approved = changes.Where(c => c.Status == ScheduleChange.Approved).OrderByDescending(c => c.DecidedAt).ToList();
        var now = approved.FirstOrDefault(c => c.Kind == ScheduleChange.Plan)?.ToDate ?? locked;
        // The transition keeps its length before the switch, so it moves with the plan.
        var moved = now is { } n && locked is { } l ? n.DayNumber - l.DayNumber : 0;
        return new(locked, now, approved.FirstOrDefault(c => c.Kind == ScheduleChange.Actual)?.ToDate,
            plan.FirstOrDefault(p => p.PlannedMode == "transition")?.PlannedStartsOn.AddDays(moved));
    }

    /// <summary><c>due</c>: the planned day has come and nobody has recorded the switch. It is never shown as switched.</summary>
    public string State(DateOnly today) =>
        Actual is not null ? "triagehub"
        : PlanNow is null ? "unplanned"
        : PlanNow <= today ? "due"
        : TransitionFrom <= today ? "transition"
        : "control";

    /// <summary>Days after (+) or before (-) the locked plan: the actual day, or today while a switch is due.</summary>
    public int? DaysFromPlan(DateOnly today) =>
        Locked is not { } locked ? null
        : Actual is { } actual ? actual.DayNumber - locked.DayNumber
        : PlanNow <= today ? today.DayNumber - locked.DayNumber
        : PlanNow!.Value.DayNumber - locked.DayNumber;
}
