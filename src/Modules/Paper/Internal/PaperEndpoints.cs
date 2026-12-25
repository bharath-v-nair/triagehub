using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Paper.Internal;

/// <summary>Keying in the paper forms of the control period (ADR 0045): the first entry, a blind second one for a sample, and settling a difference.</summary>
internal static partial class PaperEndpoints
{
    private static readonly string[] Roles = ["DEO", "HospitalManager"];
    private static readonly string[] Reasons = ["typing_error", "misread", "unclear_writing", "left_out"];
    private static readonly string[] Statuses = ["entered", "waiting", "matched", "differs", "settled"];

    /// <param name="OtherPatient">The person has checked that a form with the same content is another patient.</param>
    /// <param name="PhotoCallId">The photo reader's call when the entry began with one (ADR 0051).</param>
    internal sealed record NewForm(string? FormNo, PaperValues? Values, bool OtherPatient, Guid? PhotoCallId = null);

    internal sealed record SecondEntry(PaperValues? Values);

    internal sealed record Settlement(PaperValues? Values, string? Reason);

    public static void Map(IEndpointRouteBuilder api)
    {
        PaperPhoto.Map(api);
        var forms = api.MapGroup("/paper/forms");
        forms.MapGet("", ListAsync);
        forms.MapGet("/{id:guid}", FormAsync);
        // Not device-outbox commands: a form number, and one entry of each kind per form, make a repeat harmless.
        forms.MapPost("", AddAsync).AllowWithoutIdempotencyKey();
        forms.MapPost("/{id:guid}/second", SecondAsync).AllowWithoutIdempotencyKey();
        forms.MapPost("/{id:guid}/settle", SettleAsync).AllowWithoutIdempotencyKey();
    }

    private static async Task<IResult> ListAsync(string? status, string? formNo, HttpContext http, ICommandAuthor authors, PaperStore store, IPaperPeriods periods,
        AuditWriter audit, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (status is not null && !Statuses.Contains(status))
        {
            return Invalid("status is entered, waiting, matched, differs or settled");
        }

        var forms = await store.ListAsync(status, string.IsNullOrWhiteSpace(formNo) ? null : Clean(formNo), author.StaffId, cancel);
        var counts = await store.CountsAsync(cancel);
        var period = await periods.ForSiteAsync(author.SiteId, cancel);
        await audit.WriteAsync([new AuditEntry("record.view", "paper.form", null, author.SiteId, null, new JsonObject { ["records"] = forms.Count })], cancel);
        return TypedResults.Ok(new
        {
            period,
            counts = Statuses.ToDictionary(s => s, s => counts.GetValueOrDefault(s)),
            // The switch day can move after a form was keyed, and a second reading can show another date: such a form is not control data.
            forms = forms.Select(f => new { f.Id, f.FormNo, f.Day, f.Status, f.Zone, f.RuleZone, f.EnteredBy, f.EnteredAt, f.Mine, outsidePeriod = f.Day is { } day && period?.Has(day) != true }),
        });
    }

    private static async Task<IResult> FormAsync(Guid id, HttpContext http, ICommandAuthor authors, PaperStore store, AuditWriter audit, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (await store.FindAsync(id, cancel) is not { } form)
        {
            return NotFound();
        }

        if (form.Status == "waiting")
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "second_entry_waiting", "The first entry stays hidden until another person has keyed the form");
        }

        await audit.WriteAsync([new AuditEntry("record.view", "paper.form", id.ToString(), author.SiteId, null, null)], cancel);
        return TypedResults.Ok(new
        {
            id,
            form.FormNo,
            form.Status,
            canSettle = form.Status == "differs" && form.Entries[0].EnteredById != author.StaffId,
            entries = form.Entries.Select(e => new { e.Kind, e.Values, e.RuleZone, e.Differs, e.Reason, e.EnteredBy, e.EnteredAt }),
        });
    }

    private static async Task<IResult> AddAsync(NewForm body, HttpContext http, ICommandAuthor authors, RequestSession session, PaperStore store, PaperRules rules,
        IPaperPeriods periods, IAiCalls calls, AuditWriter audit, IIdGenerator ids, TimeProvider time, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        var formNo = Clean(body.FormNo ?? "");
        if (!FormNumber().IsMatch(formNo))
        {
            return Invalid("The form number has 1 to 20 letters, digits, - or /");
        }

        var now = time.GetUtcNow();
        var (values, ruled, refusal) = await CheckAsync(body.Values, author.SiteId, rules, null, now, cancel);
        if (refusal is not null)
        {
            return refusal;
        }

        if (await periods.ForSiteAsync(author.SiteId, cancel) is not { } period || !period.Has(values!.Day!.Value))
        {
            return Problems.Result(StatusCodes.Status409Conflict, "not_paper_period", "This hospital did not work on paper on this day");
        }

        var already = await store.LockAndCountAsync(author.SiteId, cancel);
        // The number first: with a used one, the check below would tell a second person for free whether their reading is the hidden one.
        if (await store.HasNumberAsync(author.SiteId, formNo, cancel))
        {
            return AlreadyEntered(formNo);
        }

        // After the lock of LockAndCountAsync: two forms cannot take one photo at the same time.
        if (body.PhotoCallId is { } call
            && (!await calls.AnsweredAsync(call, AiFeatures.PaperPhoto, new AiCaller(author.StaffId, author.SiteId), cancel) || await store.HasPhotoAsync(call, cancel)))
        {
            return Invalid("This photo was not read by you, or belongs to another form");
        }

        if (!body.OtherPatient && await store.SameContentAsync(author.SiteId, values.Hash(), cancel) is { } twin)
        {
            await audit.WriteAsync([new AuditEntry("paper.same_content", "paper.form", formNo, author.SiteId, null, null)], cancel);
            return Problems.Result(StatusCodes.Status409Conflict, "same_content",
                $"{(twin.Waiting ? "Another form" : $"Form {twin.FormNo}")} says exactly the same. Check that this is another patient.");
        }

        var id = ids.NewId();
        var secondEntry = PaperStore.NeedsSecondEntry(already, RandomNumberGenerator.GetInt32(PaperStore.OneIn));
        if (!await store.AddFormAsync(id, author.SiteId, formNo, secondEntry, now, cancel))
        {
            return AlreadyEntered(formNo);
        }

        await store.AddEntryAsync(id, author.SiteId, "first", values, ruled!, [], null, author.StaffId, session.DisplayName, now, cancel, body.PhotoCallId);
        await audit.WriteAsync([Entry("paper.form_entered", id, author.SiteId, new JsonObject { ["day"] = values.Day!.Value.ToString("O"), ["secondEntry"] = secondEntry, ["otherPatient"] = body.OtherPatient, ["photo"] = body.PhotoCallId is not null })], cancel);
        return TypedResults.Created($"/api/v1/paper/forms/{id}", new { id, status = secondEntry ? "waiting" : "entered", writtenZone = values.Zone, ruleZone = ruled!.Zone });
    }

    private static async Task<IResult> SecondAsync(Guid id, SecondEntry body, HttpContext http, ICommandAuthor authors, RequestSession session, PaperStore store, PaperRules rules,
        AuditWriter audit, TimeProvider time, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (await store.FindAsync(id, cancel) is not { } form)
        {
            return NotFound();
        }

        if (form.Entries[0].EnteredById == author.StaffId)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "second_person", "Another person makes the second entry");
        }

        if (form.Status != "waiting")
        {
            return NotWaiting();
        }

        var now = time.GetUtcNow();
        var (values, ruled, refusal) = await CheckAsync(body.Values, author.SiteId, rules, form.Entries[0].RuleVersionId, now, cancel);
        if (refusal is not null)
        {
            return refusal;
        }

        var differs = PaperValues.Differences(form.Entries[0].Values, values!);
        if (!await store.AddEntryAsync(id, author.SiteId, "second", values!, ruled!, differs, null, author.StaffId, session.DisplayName, now, cancel))
        {
            return NotWaiting();
        }

        await audit.WriteAsync([Entry("paper.second_entry", id, author.SiteId, new JsonObject { ["differs"] = Names(differs) })], cancel);
        return TypedResults.Ok(new { id, status = differs.Length == 0 ? "matched" : "differs", differs });
    }

    private static async Task<IResult> SettleAsync(Guid id, Settlement body, HttpContext http, ICommandAuthor authors, RequestSession session, PaperStore store, PaperRules rules,
        AuditWriter audit, TimeProvider time, CancellationToken cancel)
    {
        if (Author(http, authors) is not { } author)
        {
            return Forbidden();
        }

        if (await store.FindAsync(id, cancel) is not { } form)
        {
            return NotFound();
        }

        if (form.Entries[0].EnteredById == author.StaffId)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "second_person", "Another person than the one who made the first entry settles it");
        }

        if (form.Status != "differs")
        {
            return NotDiffering();
        }

        if (!Reasons.Contains(body.Reason))
        {
            return Invalid("reason is typing_error, misread, unclear_writing or left_out");
        }

        var now = time.GetUtcNow();
        var (values, ruled, refusal) = await CheckAsync(body.Values, author.SiteId, rules, form.Entries[0].RuleVersionId, now, cancel);
        if (refusal is not null)
        {
            return refusal;
        }

        // Both people read the other fields the same way: only the differing ones are open.
        var second = form.Entries.Single(e => e.Kind == "second");
        if (PaperValues.Differences(second.Values, values!).Except(second.Differs).Any())
        {
            return Invalid("Only the fields that differ can be settled");
        }

        if (!await store.AddEntryAsync(id, author.SiteId, "settled", values!, ruled!, [], body.Reason, author.StaffId, session.DisplayName, now, cancel))
        {
            return NotDiffering();
        }

        await audit.WriteAsync([Entry("paper.settled", id, author.SiteId, new JsonObject { ["fields"] = Names(second.Differs), ["reason"] = body.Reason })], cancel);
        return TypedResults.Ok(new { id, status = "settled" });
    }

    private static async Task<(PaperValues? Values, RuleResult? Rules, IResult? Refusal)> CheckAsync(PaperValues? sent, Guid siteId, PaperRules rules, Guid? versionId,
        DateTimeOffset now, CancellationToken cancel)
    {
        if (sent is null || sent.Problem(now) is not null)
        {
            return (null, null, Invalid(sent?.Problem(now) ?? "The form needs its values"));
        }

        var values = sent.Normal();
        return await rules.EvaluateAsync(siteId, values, versionId, now, cancel) is { } ruled
            ? (values, ruled, null)
            : (null, null, Problems.Result(StatusCodes.Status409Conflict, "no_rule_version", "This hospital has no rule version yet"));
    }

    internal static CommandAuthor? Author(HttpContext http, ICommandAuthor authors) => authors.Resolve(http) is { } author && author.InRole(Roles) ? author : null;

    private static string Clean(string formNo) => formNo.Trim().ToUpperInvariant();

    private static JsonArray Names(string[] fields) => [.. fields.Select(f => JsonValue.Create(f))];

    private static AuditEntry Entry(string action, Guid id, Guid site, JsonObject after) => new(action, "paper.form", id.ToString(), site, null, after);

    internal static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "The data entry operator and the hospital manager key in the paper forms of their site");

    private static IResult NotFound() => Problems.Result(StatusCodes.Status404NotFound, "not_found", "No paper form with this id at this site");

    private static IResult AlreadyEntered(string formNo) => Problems.Result(StatusCodes.Status409Conflict, "already_entered", $"Form {formNo} is already entered");

    private static IResult NotWaiting() => Problems.Result(StatusCodes.Status409Conflict, "not_waiting", "This form does not wait for a second entry");

    private static IResult NotDiffering() => Problems.Result(StatusCodes.Status409Conflict, "not_differing", "This form has no open difference");

    private static IResult Invalid(string title) => Problems.Result(StatusCodes.Status400BadRequest, "invalid_form", title);

    [GeneratedRegex("^[A-Z0-9][A-Z0-9/-]{0,19}$")]
    private static partial Regex FormNumber();
}
