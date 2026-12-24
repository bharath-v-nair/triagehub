using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Trial.Internal.Practice;

/// <summary>
/// Training mode for the hospital's own staff (S17, ADR 0043): the practice patients, a practice triage with its feedback, and
/// the device's connection check. Nothing here touches a clinical table, the outbox or the token counter.
/// </summary>
internal static class PracticeEndpoints
{
    /// <summary>A check of fewer requests says little about a network that drops now and then.</summary>
    internal const int ChecksNeeded = 20;

    /// <summary>The read limit of NFR N2, measured from the device.</summary>
    internal const int SlowMs = 500;

    private static readonly string[] Triagers = ["Nurse", "Doctor"];
    private static readonly string[] EdDevices = ["desk", "tablet", "workstation"];
    private static readonly string[] Zones = ["red", "yellow", "green"];

    internal sealed record AttemptBody(JsonObject? Inputs, string? ConfirmedZone);

    internal sealed record CheckBody(int Sent, int Failed, int? P95Ms);

    public static void Map(IEndpointRouteBuilder api)
    {
        // Not device-outbox commands: a repeat only adds one more practice row.
        var training = api.MapGroup("/training").AllowWithoutIdempotencyKey();
        training.MapGet("/practice", ListAsync);
        training.MapPost("/practice/{caseId}", AttemptAsync);
        training.MapPost("/network-check", CheckAsync);
    }

    private static async Task<IResult> ListAsync(RequestSession session, TrialDbContext db, CancellationToken cancel)
    {
        if (session.IsCentral || session.SiteId is not { } site)
        {
            return Forbidden();
        }

        var triager = session.Roles.Any(Triagers.Contains);
        var staff = session.StaffId!.Value;
        var passed = !triager ? [] : await db.PracticeAttempts.AsNoTracking().Where(a => a.StaffId == staff && a.Passed).Select(a => a.CaseId).Distinct().ToListAsync(cancel);
        var check = await db.NetworkChecks.AsNoTracking().Where(c => c.SiteId == site && c.DeviceId == session.DeviceId)
            .OrderByDescending(c => c.At).Select(c => new { c.At, c.Sent, c.Failed, c.P95Ms, c.Passed }).FirstOrDefaultAsync(cancel);
        return TypedResults.Ok(new
        {
            cases = !triager ? [] : PracticeCases.All.Select(c => new
            {
                c.Id,
                c.Token,
                c.Age,
                c.AgeUnit,
                c.Sex,
                c.Story,
                c.Found,
                passed = passed.Contains(c.Id),
            }),
            lastCheck = check,
            canCheck = EdDevices.Contains(session.DeviceKind),
        });
    }

    private static async Task<IResult> AttemptAsync(
        string caseId, AttemptBody body, RequestSession session, TrialDbContext db, IRuleVersions versions, IRuleEvaluator rules,
        TimeProvider time, IIdGenerator ids, CancellationToken cancel)
    {
        if (session.IsCentral || session.SiteId is not { } site || !session.Roles.Any(Triagers.Contains))
        {
            return Forbidden();
        }

        if (PracticeCases.All.FirstOrDefault(c => c.Id == caseId) is not { } practice)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No practice patient with this id");
        }

        if (body.Inputs is null || !Zones.Contains(body.ConfirmedZone))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_attempt", "The readings and a zone of red, yellow or green are required");
        }

        var now = time.GetUtcNow();
        if (await versions.InEffectAsync(site, now, cancel) is not { } version)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "no_rule_version", "No rule version is in effect at this hospital");
        }

        var answer = rules.Evaluate(version.Definition, practice.Inputs.ToJsonString());
        if (!Zones.Contains(answer.Suggestion))
        {
            // A newer rule version may ask for something the made-up patient does not have; PracticeCaseTests asks this of every version in rules/.
            return Problems.Result(StatusCodes.Status409Conflict, "case_outdated", "The rules in effect cannot score this practice patient yet");
        }

        var differences = PracticeCases.Differences(practice, body.Inputs);
        var passed = body.ConfirmedZone == answer.Suggestion && differences.Count == 0;
        db.PracticeAttempts.Add(new PracticeAttempt
        {
            Id = ids.NewId(),
            SiteId = site,
            StaffId = session.StaffId!.Value,
            CaseId = practice.Id,
            At = now,
            RuleVersionId = version.Id,
            ExpectedZone = answer.Suggestion,
            ChosenZone = body.ConfirmedZone!,
            WrongFields = [.. differences.Select(d => d.Field).Distinct()],
            Passed = passed,
        });
        await db.SaveChangesAsync(cancel);
        return TypedResults.Ok(new { passed, chosenZone = body.ConfirmedZone, expectedZone = answer.Suggestion, answer.FiredRules, differences });
    }

    private static async Task<IResult> CheckAsync(CheckBody body, RequestSession session, TrialDbContext db, TimeProvider time, IIdGenerator ids, CancellationToken cancel)
    {
        if (session.IsCentral || session.SiteId is not { } site || !EdDevices.Contains(session.DeviceKind))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The connection check runs on the hospital's own desk, tablet or workstation");
        }

        if (body.Sent is < ChecksNeeded or > 200 || body.Failed < 0 || body.Failed > body.Sent || body.P95Ms is < 0 or > 600_000
            || (body.P95Ms is null) != (body.Failed == body.Sent))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_check", $"A check counts {ChecksNeeded} to 200 requests, the failed ones, and the time of the answered ones");
        }

        var check = new NetworkCheck
        {
            Id = ids.NewId(),
            SiteId = site,
            DeviceId = session.DeviceId!.Value,
            StaffId = session.StaffId!.Value,
            At = time.GetUtcNow(),
            Sent = body.Sent,
            Failed = body.Failed,
            P95Ms = body.P95Ms,
            Passed = body.Failed == 0 && body.P95Ms <= SlowMs,
        };
        db.NetworkChecks.Add(check);
        await db.SaveChangesAsync(cancel);
        return TypedResults.Ok(new { check.At, check.Sent, check.Failed, check.P95Ms, check.Passed });
    }

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Training is for the hospital's own staff");
}
