using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Rules.Internal;

/// <summary>
/// S12 rules workbench (ADR 0035): versions, one open draft, limits and zones changed through fields, golden cases, and a
/// publish that needs every golden case green on the server and the sign-off of a second person. Publishing changes no
/// site: a rollout is a separate step (ADR 0007).
/// </summary>
internal static class WorkbenchEndpoints
{
    private const string Author = "ClinicalArchitect";
    private static readonly string[] Signers = [Author, "PI"];
    private static readonly string[] Zones = ["red", "yellow", "green"];

    internal sealed record LimitValue(int Index, decimal Value);

    internal sealed record RuleBody(IReadOnlyList<LimitValue>? Limits, string? Zone, string? Label, string? Reason);

    internal sealed record CaseBody(string? Reason, int Revision);

    /// <param name="Decision">publish or return.</param>
    /// <param name="Revision">The draft's revision the signer read; a draft that changed since is not signed.</param>
    internal sealed record SignOffBody(string? Decision, string? Note, Guid DraftId, int Revision);

    public static void Map(IEndpointRouteBuilder api)
    {
        var rules = api.MapGroup("/rules");
        rules.MapGet("/versions", VersionsAsync);
        rules.MapGet("/versions/{id:guid}", VersionAsync);
        // Not device-outbox commands: each sets a state, so a repeat ends in the same place or in a clear 409.
        rules.MapPost("/draft", StartAsync).AllowWithoutIdempotencyKey();
        rules.MapPut("/draft/rules/{ruleId}", EditAsync).AllowWithoutIdempotencyKey();
        rules.MapDelete("/draft/rules/{ruleId}", UndoAsync).AllowWithoutIdempotencyKey();
        rules.MapPut("/draft/cases/{caseId}", ExpectAsync).AllowWithoutIdempotencyKey();
        rules.MapPost("/draft/submit", SubmitAsync).AllowWithoutIdempotencyKey();
        rules.MapPost("/draft/sign-off", SignOffAsync).AllowWithoutIdempotencyKey();
        rules.MapDelete("/draft", DiscardAsync).AllowWithoutIdempotencyKey();
    }

    private static async Task<IResult> VersionsAsync(RequestSession session, RulesDbContext db, TimeProvider time, CancellationToken cancel)
    {
        if (!Reads(session))
        {
            return Forbidden();
        }

        var now = time.GetUtcNow();
        var versions = await db.Versions.AsNoTracking().OrderByDescending(v => v.VersionNo)
            .Select(v => new { v.Id, v.VersionNo, v.Status, v.PublishedAt }).ToListAsync(cancel);
        var drafts = await db.Drafts.AsNoTracking().Where(d => d.Status != "discarded")
            .Select(d => new { d.Id, d.AuthorName, d.SignedByName, d.SignedAt, d.GoldenCases }).ToDictionaryAsync(d => d.Id, cancel);
        var inEffect = (await db.Rollouts.AsNoTracking().Where(r => r.EffectiveFrom <= now).ToListAsync(cancel))
            .GroupBy(r => r.SiteId).Select(g => g.MaxBy(r => r.EffectiveFrom)!.RuleVersionId).CountBy(id => id).ToDictionary();
        var open = await OpenAsync(db, cancel);
        return TypedResults.Ok(new
        {
            versions = versions.Select(v => new
            {
                id = v.Id,
                versionNo = v.VersionNo,
                status = v.Status,
                publishedAt = v.PublishedAt,
                sitesInEffect = inEffect.GetValueOrDefault(v.Id),
                author = drafts.GetValueOrDefault(v.Id)?.AuthorName,
                signedBy = drafts.GetValueOrDefault(v.Id)?.SignedByName,
                goldenCases = drafts.GetValueOrDefault(v.Id)?.GoldenCases,
            }),
            draft = open is null ? null : new
            {
                id = open.Id,
                versionNo = open.VersionNo,
                basedOn = open.BasedOn,
                status = open.Status,
                author = open.AuthorName,
                createdAt = open.CreatedAt,
                revision = open.Revision,
                returnNote = open.ReturnNote,
                mine = open.AuthorId == session.StaffId,
            },
            canWrite = session.InRole(Author),
        });
    }

    /// <summary>A version or the open draft in full: its rules with the limits as fields, and the golden cases with what it expects.</summary>
    private static async Task<IResult> VersionAsync(Guid id, RequestSession session, RulesDbContext db, CancellationToken cancel)
    {
        if (!Reads(session))
        {
            return Forbidden();
        }

        var draft = await db.Drafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id && d.Status != "discarded", cancel);
        var text = draft?.Definition ?? await db.Versions.AsNoTracking().Where(v => v.Id == id).Select(v => v.Definition).FirstOrDefaultAsync(cancel);
        if (text is null)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No rule version with this id");
        }

        var definition = JsonNode.Parse(text)!;
        var expected = Expected(draft);
        var reasons = Reasons(draft);
        return TypedResults.Ok(new
        {
            id,
            versionNo = (int)definition["versionNo"]!,
            definition,
            rules = definition["rules"]!.AsArray().Select(r => new
            {
                id = (string)r!["id"]!,
                label = (string)r["label"]!,
                section = (string)r["section"]!,
                source = (string)r["source"]!,
                effect = (string)r["effect"]!,
                zone = (string?)r["zone"],
                gapFill = (bool)r["gapFill"]!,
                appliesTo = (string)r["appliesTo"]!,
                limits = RuleSetEditor.Limits(r),
                reason = reasons.GetValueOrDefault((string)r["id"]!),
            }),
            // Version 1 lacks inputs the cases answer, so they are no test of it.
            cases = (id == RulesDbContext.Version1 ? [] : GoldenCases.With(expected)).Select(c => new
            {
                id = c.Id,
                title = c.Title,
                inputs = c.Inputs,
                suggestion = c.Suggestion,
                firedRules = c.FiredRules,
                screenItems = c.ScreenItems,
                alerts = c.Alerts,
                reason = expected.GetValueOrDefault(c.Id)?.Reason,
            }),
        });
    }

    /// <summary>A draft from the newest published version. One draft is open at a time, so two people never publish past each other.</summary>
    private static async Task<IResult> StartAsync(RequestSession session, RulesDbContext db, IIdGenerator ids, TimeProvider time, CancellationToken cancel)
    {
        if (!Writes(session))
        {
            return Forbidden();
        }

        var newest = await db.Versions.AsNoTracking().Where(v => v.Status == "published").OrderByDescending(v => v.VersionNo).FirstAsync(cancel);
        var before = await db.Drafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == newest.Id, cancel);
        var definition = JsonNode.Parse(newest.Definition)!;
        var versionNo = newest.VersionNo + 1;
        definition["versionNo"] = versionNo;
        definition["provisional"] = true;
        definition["notice"] = $"v{versionNo} provisional: demo only, not clinically approved";
        var draft = new RuleDraft
        {
            Id = ids.NewId(),
            BasedOn = newest.Id,
            VersionNo = versionNo,
            Definition = definition.ToJsonString(),
            Reasons = "{}",
            Expected = before?.Expected ?? "{}", // what an earlier version changed on purpose stays expected
            Status = RuleDraft.Editing,
            AuthorId = session.StaffId!.Value,
            AuthorName = session.DisplayName,
            CreatedAt = time.GetUtcNow(),
        };
        db.Drafts.Add(draft);
        try
        {
            await db.SaveChangesAsync(cancel);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Problems.Result(StatusCodes.Status409Conflict, "draft_open", "A draft is already open");
        }

        return TypedResults.Created($"/api/v1/rules/versions/{draft.Id}", new { id = draft.Id });
    }

    private static async Task<IResult> EditAsync(
        string ruleId, RuleBody body, RequestSession session, RulesDbContext db, AuditWriter audit, IRuleEvaluator evaluator, CancellationToken cancel)
    {
        var (draft, refusal) = await EditableAsync(session, db, cancel);
        if (draft is null)
        {
            return refusal!;
        }

        var definition = JsonNode.Parse(draft.Definition)!;
        if (RuleSetEditor.Rule(definition, ruleId) is not { } rule)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No rule with this id in the draft");
        }

        var (reason, label) = (body.Reason?.Trim(), body.Label?.Trim());
        if (reason is not { Length: > 0 and <= 300 } || label is { Length: 0 or > 120 } || (body.Zone is not null && ((string?)rule["effect"] != "zone" || !Zones.Contains(body.Zone))))
        {
            return Invalid("A change needs a reason of up to 300 characters, and a zone of Red, Yellow or Green for a zone rule");
        }

        var (before, old) = (Facts(rule), RuleSetEditor.Limits(rule));
        foreach (var limit in body.Limits ?? [])
        {
            if (limit.Value is < 0 or > 10_000 || !RuleSetEditor.SetLimit(rule, limit.Index, limit.Value))
            {
                return Invalid("A limit is a number from 0 to 10000, and one the rule has");
            }
        }

        if (body.Zone is not null)
        {
            rule["zone"] = body.Zone;
        }

        if (label is not null)
        {
            rule["label"] = label;
        }

        var after = Facts(rule);
        if (JsonNode.DeepEquals(before, after))
        {
            return Invalid("Nothing in the rule changed");
        }

        if (!RuleSetEditor.LabelFits((string)before["label"]!, old, (string)after["label"]!, RuleSetEditor.Limits(rule)))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "label_not_the_limit", "The label must name the limits as they are now, and no other new number");
        }

        var text = definition.ToJsonString();
        if (evaluator.Lint(text) is { Count: > 0 })
        {
            return Invalid("The rule would no longer pass the safety checks");
        }

        draft.Definition = text;
        draft.Reasons = JsonSerializer.Serialize(new Dictionary<string, string>(Reasons(draft)) { [ruleId] = reason });
        return await SaveAsync(db, audit, new AuditEntry("rules.draft_edit", "rules.draft", draft.Id.ToString(), null, before, With(after, ruleId)), cancel);
    }

    /// <summary>Puts one rule back to how the version before has it.</summary>
    private static async Task<IResult> UndoAsync(string ruleId, RequestSession session, RulesDbContext db, AuditWriter audit, CancellationToken cancel)
    {
        var (draft, refusal) = await EditableAsync(session, db, cancel);
        if (draft is null)
        {
            return refusal!;
        }

        var original = RuleSetEditor.Rule(JsonNode.Parse(await db.Versions.Where(v => v.Id == draft.BasedOn).Select(v => v.Definition).FirstAsync(cancel))!, ruleId);
        var definition = JsonNode.Parse(draft.Definition)!;
        if (original is null || RuleSetEditor.Rule(definition, ruleId) is not { } rule)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No rule with this id in the draft");
        }

        var before = Facts(rule);
        rule.ReplaceWith(original.DeepClone());
        draft.Definition = definition.ToJsonString();
        draft.Reasons = JsonSerializer.Serialize(Reasons(draft).Where(r => r.Key != ruleId).ToDictionary());
        return await SaveAsync(db, audit, new AuditEntry("rules.draft_undo", "rules.draft", draft.Id.ToString(), null, before, With(Facts(original), ruleId)), cancel);
    }

    /// <summary>Accepts what the draft now gives for one golden case as the expected result, with the reason. The server computes it.</summary>
    private static async Task<IResult> ExpectAsync(
        string caseId, CaseBody body, RequestSession session, RulesDbContext db, AuditWriter audit, IRuleEvaluator evaluator, CancellationToken cancel)
    {
        var (draft, refusal) = await EditableAsync(session, db, cancel);
        if (draft is null)
        {
            return refusal!;
        }

        if (body.Revision != draft.Revision)
        {
            return Changed();
        }

        var expected = Expected(draft);
        if (GoldenCases.With(expected).FirstOrDefault(c => c.Id == caseId) is not { } golden)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No golden case with this id");
        }

        if (body.Reason?.Trim() is not { Length: > 0 and <= 300 } reason)
        {
            return Invalid("A new expected result needs a reason of up to 300 characters");
        }

        var result = evaluator.Evaluate(draft.Definition, golden.Inputs.ToJsonString());
        draft.Expected = JsonSerializer.Serialize(new Dictionary<string, ExpectedResult>(expected)
        {
            [caseId] = new(result.Suggestion, result.FiredRules,
            golden.ScreenItems is null ? null : result.ScreenItems, golden.Alerts is null ? null : result.Alerts, reason)
        });
        return await SaveAsync(db, audit, new AuditEntry("rules.draft_expect", "rules.draft", draft.Id.ToString(), null,
            Outcome(caseId, golden.Suggestion, golden.FiredRules), Outcome(caseId, result.Suggestion, result.FiredRules)), cancel);
    }

    private static async Task<IResult> SubmitAsync(RequestSession session, RulesDbContext db, AuditWriter audit, CancellationToken cancel)
    {
        var (draft, refusal) = await EditableAsync(session, db, cancel);
        if (draft is null)
        {
            return refusal!;
        }

        if (Reasons(draft).Count == 0)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "nothing_changed", "The draft changes no rule");
        }

        draft.Status = RuleDraft.Submitted; // an earlier return note stays for the signer to check
        return await SaveAsync(db, audit, null, cancel);
    }

    private static async Task<IResult> SignOffAsync(
        SignOffBody body, RequestSession session, RulesDbContext db, RequestTransaction transaction, AuditWriter audit, IRuleEvaluator evaluator, TimeProvider time, CancellationToken cancel)
    {
        if (!Reads(session))
        {
            return Forbidden();
        }

        // Locked, so an edit or a second sign-off waits: what the cases ran on is what gets published.
        var draft = await db.Drafts.FromSql($"select * from rules.draft where status = 'submitted' for update").FirstOrDefaultAsync(cancel);
        if (draft is null)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "not_submitted", "No draft waits for a sign-off");
        }

        if (draft.AuthorId == session.StaffId)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "second_person", "Another person signs off your draft");
        }

        if (body.DraftId != draft.Id || body.Revision != draft.Revision)
        {
            return Changed();
        }

        if (body.Decision == "return" && body.Note?.Trim() is { Length: > 0 and <= 300 } note)
        {
            (draft.Status, draft.ReturnNote) = (RuleDraft.Editing, note);
            return await SaveAsync(db, audit, null, cancel);
        }

        if (body.Decision != "publish")
        {
            return Invalid("A sign-off is publish, or return with a note of up to 300 characters");
        }

        var expected = Expected(draft);
        if (evaluator.Lint(draft.Definition) is { Count: > 0 })
        {
            return Problems.Result(StatusCodes.Status409Conflict, "lint_failed", "The rules do not pass the safety checks");
        }

        // The cases run here, not in the database, so this transaction is idle meanwhile. The role's limit of 30 s would end it on a
        // slow server and every sign-off with it; the transaction keeps the draft locked, which is what a sign-off needs.
        await using (var patience = transaction.CreateCommand("set local idle_in_transaction_session_timeout = '5min'"))
        {
            await patience.ExecuteNonQueryAsync(cancel);
        }

        if (GoldenCases.Failures(evaluator, draft.Definition, expected) is { Count: > 0 } failed)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "golden_cases_failed", $"{failed.Count} golden cases fail on the server, the first is {failed[0]}");
        }

        await using (var publish = transaction.CreateCommand("select rules.publish_draft($1, $2, $3, $4, $5)",
            draft.Id, session.StaffId!.Value, session.DisplayName, time.GetUtcNow(), GoldenCases.With(expected).Count))
        {
            await publish.ExecuteNonQueryAsync(cancel);
        }

        await audit.WriteAsync([new AuditEntry("rules.publish", "rules.rule_version", draft.Id.ToString(), null, null, new JsonObject { ["versionNo"] = draft.VersionNo })], cancel);
        return TypedResults.Ok(new { id = draft.Id, versionNo = draft.VersionNo });
    }

    private static async Task<IResult> DiscardAsync(RequestSession session, RulesDbContext db, AuditWriter audit, CancellationToken cancel)
    {
        // Any architect may discard, so a draft whose author is away blocks nobody.
        var (draft, refusal) = await EditableAsync(session, db, cancel, authorOnly: false);
        if (draft is null)
        {
            return refusal!;
        }

        draft.Status = "discarded";
        return await SaveAsync(db, audit, null, cancel);
    }

    private static async Task<(RuleDraft? Draft, IResult? Refusal)> EditableAsync(
        RequestSession session, RulesDbContext db, CancellationToken cancel, bool authorOnly = true)
    {
        if (!Writes(session))
        {
            return (null, Forbidden());
        }

        var draft = await db.Drafts.FromSql($"select * from rules.draft where status in ('editing', 'submitted') for update").FirstOrDefaultAsync(cancel);
        return draft switch
        {
            null => (null, Problems.Result(StatusCodes.Status404NotFound, "no_draft", "No draft is open")),
            { Status: RuleDraft.Submitted } => (null, Problems.Result(StatusCodes.Status409Conflict, "waits_for_sign_off", "The draft waits for a sign-off and cannot change")),
            // One author per draft: a second editor could otherwise sign off a change of their own.
            _ when authorOnly && draft.AuthorId != session.StaffId => (null, Problems.Result(StatusCodes.Status403Forbidden, "not_the_author", "Only the person who started this draft changes it")),
            _ => (draft, null),
        };
    }

    private static async Task<IResult> SaveAsync(RulesDbContext db, AuditWriter audit, AuditEntry? entry, CancellationToken cancel)
    {
        await db.SaveChangesAsync(cancel); // a change of status is audited by the update itself
        await audit.WriteAsync(entry is null ? [] : [entry], cancel);
        return TypedResults.NoContent();
    }

    private static Task<RuleDraft?> OpenAsync(RulesDbContext db, CancellationToken cancel) =>
        db.Drafts.AsNoTracking().FirstOrDefaultAsync(d => d.Status == RuleDraft.Editing || d.Status == RuleDraft.Submitted, cancel);

    private static Dictionary<string, string> Reasons(RuleDraft? draft) =>
        draft is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(draft.Reasons)!;

    private static Dictionary<string, ExpectedResult> Expected(RuleDraft? draft) =>
        draft is null ? [] : JsonSerializer.Deserialize<Dictionary<string, ExpectedResult>>(draft.Expected)!;

    /// <summary>What an edit may change, for the audit row.</summary>
    private static JsonObject Facts(JsonNode rule) => new()
    {
        ["zone"] = (string?)rule["zone"],
        ["label"] = (string?)rule["label"],
        ["limits"] = new JsonArray([.. RuleSetEditor.Limits(rule).Select(l => JsonValue.Create(l.Value))]),
    };

    private static JsonObject With(JsonObject facts, string ruleId)
    {
        facts["rule"] = ruleId;
        return facts;
    }

    private static JsonObject Outcome(string caseId, string suggestion, IEnumerable<string> firedRules) =>
        new() { ["case"] = caseId, ["suggestion"] = suggestion, ["firedRules"] = new JsonArray([.. firedRules.Select(r => JsonValue.Create(r))]) };

    private static bool Reads(RequestSession session) => session.IsCentral && Signers.Any(session.InRole);

    private static bool Writes(RequestSession session) => session.IsCentral && session.InRole(Author);

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The clinical architect writes rules; the architect or the principal investigator signs off");

    private static IResult Changed() => Problems.Result(StatusCodes.Status409Conflict, "draft_changed", "The draft changed after you opened it. Read it again");

    private static IResult Invalid(string title) => Problems.Result(StatusCodes.Status400BadRequest, "invalid_change", title);
}
