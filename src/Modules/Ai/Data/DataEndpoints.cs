using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Data;

/// <summary>
/// The data assistant's API (ADR 0032), for a site's admin or doctor: ask (drafts a query), run (runs a stored draft) and
/// the weekly report. Not device-outbox commands, so no idempotency key. An outcome the screen can show is a 200.
/// </summary>
internal static class DataEndpoints
{
    internal sealed record AskBody(string? Question);

    internal sealed record RunBody(Guid DraftId);

    public static void Map(IEndpointRouteBuilder api)
    {
        var data = api.MapGroup("/ai/data");
        data.MapGet("/status", Status);
        data.MapPost("/ask", AskAsync).AllowWithoutIdempotencyKey();
        data.MapPost("/run", RunAsync).AllowWithoutIdempotencyKey();
        data.MapGet("/report", ReportAsync);
    }

    /// <summary>Read when the screen opens, so a server without the analyst connection says so before anyone types.</summary>
    private static IResult Status(HttpContext http, ICommandAuthor authors, DataAssistant assistant) =>
        Caller(http, authors) is null ? Forbidden() : TypedResults.Ok(assistant.Status);

    private static async Task<IResult> AskAsync(AskBody body, HttpContext http, ICommandAuthor authors, DataAssistant assistant, CancellationToken cancel)
    {
        if (Caller(http, authors) is not { } caller)
        {
            return Forbidden();
        }

        var question = (body.Question ?? "").Trim();
        if (question.Length is 0 or > DataAssistant.MaxQuestionChars)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_question", DataMessages.InvalidQuestion);
        }

        try
        {
            return TypedResults.Ok(await assistant.AskAsync(caller, question, cancel));
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            assistant.LogFault(e);
            return TypedResults.Ok(new DataDraft(Guid.Empty, DataOutcomes.Unavailable, null, null, DataMessages.Unavailable));
        }
    }

    private static async Task<IResult> RunAsync(RunBody body, HttpContext http, ICommandAuthor authors, DataAssistant assistant, CancellationToken cancel)
    {
        if (Caller(http, authors) is not { } caller)
        {
            return Forbidden();
        }

        try
        {
            return await assistant.RunAsync(caller, body.DraftId, cancel) is { } run
                ? TypedResults.Ok(run)
                : Problems.Result(StatusCodes.Status404NotFound, "not_found", "No query of yours with this id. Ask the question again.");
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            assistant.LogFault(e);
            return TypedResults.Ok(new DataRun(DataOutcomes.Unavailable, [], [], true, false, 0, 0, DataMessages.Unavailable));
        }
    }

    private static async Task<IResult> ReportAsync(int week, HttpContext http, ICommandAuthor authors, DataAssistant assistant, CancellationToken cancel)
    {
        if (Caller(http, authors) is not { } caller)
        {
            return Forbidden();
        }

        if (week is < 1 or > 13)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_week", "A pilot week from 1 to 13");
        }

        try
        {
            return TypedResults.Ok(await assistant.ReportAsync(caller, week, cancel));
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            assistant.LogFault(e);
            return TypedResults.Ok(new DataReport(DataOutcomes.Unavailable, null, DataMessages.ReportUnavailable));
        }
    }

    private static AiCaller? Caller(HttpContext http, ICommandAuthor authors) =>
        authors.Resolve(http) is { } author && author.InRole("Admin", "Doctor") ? new AiCaller(author.StaffId, author.SiteId) : null;

    private static IResult Forbidden() =>
        Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "A doctor or an admin of this site asks the pilot data");
}
