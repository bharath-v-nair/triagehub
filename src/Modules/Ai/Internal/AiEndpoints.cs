using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>
/// The suggestion ledger and the feature switches (ADR 0029). Rows are site-scoped by row-level security like every
/// site table: another site's call is simply not found.
/// </summary>
internal static class AiEndpoints
{
    private static readonly string[] Decisions = ["accepted", "edited", "rejected"];

    /// <summary>Why a feature was switched: a code, never free text (free text could carry a patient's name into the audit log).</summary>
    private static readonly string[] SwitchReasons = ["incident", "cost", "evaluation", "maintenance", "other"];
    private static readonly string[] Readers = ["Admin", "HospitalManager", "ClinicalArchitect", "PI", "Coordinator", "Analyst"];

    public static void Map(IEndpointRouteBuilder api)
    {
        var ai = api.MapGroup("/ai");
        ai.MapPost("/calls/{callId:guid}/reviews", ReviewAsync);
        ai.MapGet("/acceptance", AcceptanceAsync);
        ai.MapGet("/features", FeaturesAsync);
        ai.MapPut("/features/{feature}", SwitchAsync);
    }

    internal sealed record FieldReview(string Field, string Decision);

    internal sealed record ReviewBody(IReadOnlyList<FieldReview> Fields);

    internal sealed record SwitchBody(bool Enabled, string? Reason);

    /// <summary>Records what staff did with each suggested field of a call: accepted, edited or rejected. Once per field.</summary>
    private static async Task<IResult> ReviewAsync(
        Guid callId, ReviewBody body, HttpContext http, AiDbContext db, ICommandAuthor authors, IIdGenerator ids,
        TimeProvider time, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Site staff review AI suggestions");
        }

        if (await db.Calls.AsNoTracking().FirstOrDefaultAsync(c => c.Id == callId, cancel) is not { } call)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No AI call with this id");
        }

        // Only the person who saw the suggestion says what they did with it: the acceptance rate is the evaluation measure.
        if (call.StaffId != author.StaffId)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "not_your_call", "Only the person who asked for this suggestion reviews it");
        }

        if (call.Outcome != "suggested")
        {
            return Problems.Result(StatusCodes.Status409Conflict, "no_suggestion", "This call suggested no fields");
        }

        if (body.Fields is not { Count: > 0 } fields
            || fields.Any(f => !call.Fields.Contains(f.Field, StringComparer.Ordinal) || !Decisions.Contains(f.Decision))
            || fields.Select(f => f.Field).Distinct(StringComparer.Ordinal).Count() != fields.Count)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_review", "Each field once, a field the call suggested, and accepted, edited or rejected");
        }

        var reviewed = fields.Select(f => f.Field).ToList();
        if (await db.Reviews.AnyAsync(r => r.CallId == callId && reviewed.Contains(r.Field), cancel))
        {
            return Problems.Result(StatusCodes.Status409Conflict, "already_reviewed", "A field of this call was already reviewed");
        }

        var now = time.GetUtcNow();
        db.Reviews.AddRange(fields.Select(f => new SuggestionReview
        {
            Id = ids.NewId(),
            SiteId = call.SiteId,
            CallId = callId,
            Feature = call.Feature,
            Field = f.Field,
            Decision = f.Decision,
            StaffId = author.StaffId,
            ReviewedAt = now,
        }));
        try
        {
            await db.SaveChangesAsync(cancel);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A second review of the same field raced this one past the check above.
            return Problems.Result(StatusCodes.Status409Conflict, "already_reviewed", "A field of this call was already reviewed");
        }

        return TypedResults.Created($"/api/v1/ai/calls/{callId}/reviews", new { callId, reviewed = fields.Count });
    }

    /// <summary>
    /// Acceptance rate per field over the last <paramref name="days"/> days: accepted ÷ reviewed. Edited counts as not
    /// accepted (the model was wrong). Central roles see every site; site roles see their own.
    /// </summary>
    private static async Task<IResult> AcceptanceAsync(
        string feature, int? days, RequestSession session, AiDbContext db, TimeProvider time, CancellationToken cancel)
    {
        if (!Readers.Any(session.InRole))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Managers, admins and the study team read acceptance rates");
        }

        if (!AiFeatures.All.Contains(feature) || days is < 1 or > 366)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_query", "A known feature and 1 to 366 days");
        }

        var since = time.GetUtcNow().AddDays(-(days ?? 30));
        var counts = await db.Reviews.AsNoTracking()
            .Where(r => r.Feature == feature && r.ReviewedAt >= since)
            .GroupBy(r => new { r.Field, r.Decision })
            .Select(g => new { g.Key.Field, g.Key.Decision, Count = g.Count() })
            .ToListAsync(cancel);

        var fields = counts.GroupBy(c => c.Field).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            int Of(string decision) => g.Where(c => c.Decision == decision).Sum(c => c.Count);
            var (accepted, edited, rejected) = (Of("accepted"), Of("edited"), Of("rejected"));
            var total = accepted + edited + rejected;
            return new { field = g.Key, accepted, edited, rejected, acceptanceRate = Math.Round((decimal)accepted / total, 3) };
        });
        return TypedResults.Ok(new { feature, days = days ?? 30, fields });
    }

    /// <summary>Each feature and whether it is on at the caller's site, and what the voice entry panel may offer.</summary>
    private static async Task<IResult> FeaturesAsync(HttpContext http, ICommandAuthor authors, IFeatureSwitches switches, AiOptions options, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Site staff only");
        }

        var features = new List<object>();
        foreach (var feature in AiFeatures.All)
        {
            features.Add(new { feature, enabled = await switches.IsOnAsync(author.SiteId, feature, cancel) });
        }

        // Example sentences only where answers are replayed (the demo): made-up readings have no place beside a real patient.
        return TypedResults.Ok(new { features, voice = new { microphone = options.VoiceMicrophone, examples = options.Mode == AiMode.Replay ? Voice.VoiceEndpoints.Examples : [] }, paperPhoto = new { allowed = options.PaperPhotos, examples = options.Mode == AiMode.Replay } });
    }

    /// <summary>A site admin switches a feature on or off for the site; the next call sees it (no cache, no restart).</summary>
    private static async Task<IResult> SwitchAsync(
        string feature, SwitchBody body, HttpContext http, AiDbContext db, RequestTransaction transaction, ICommandAuthor authors,
        TimeProvider time, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author || !author.InRole("Admin") || transaction.Scope?.Kind != "site")
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "A site admin switches AI features");
        }

        if (!AiFeatures.All.Contains(feature) || (body.Reason is not null && !SwitchReasons.Contains(body.Reason)))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_switch", "A known feature, and a reason of incident, cost, evaluation, maintenance or other");
        }

        var row = await db.Switches.FirstOrDefaultAsync(s => s.SiteId == author.SiteId && s.Feature == feature, cancel);
        if (row is null)
        {
            row = new FeatureSwitch { SiteId = author.SiteId, Feature = feature };
            db.Switches.Add(row);
        }

        (row.Enabled, row.Reason, row.ChangedBy, row.ChangedAt) = (body.Enabled, body.Reason, author.StaffId, time.GetUtcNow());
        await db.SaveChangesAsync(cancel);
        return TypedResults.Ok(new { feature, enabled = row.Enabled });
    }
}
