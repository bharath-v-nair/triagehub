using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Protocol;

/// <summary>
/// <c>POST /api/v1/ai/protocol/ask</c> (ADR 0031). A question is not a command from the device outbox, so it needs no
/// idempotency key; asking twice simply asks twice. Every outcome is a 200 with the server's text, except a bad request.
/// </summary>
internal static class ProtocolEndpoints
{
    internal sealed record AskBody(string? Question);

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/ai/protocol/ask", AskAsync).AllowWithoutIdempotencyKey();

    private static async Task<IResult> AskAsync(
        AskBody body, HttpContext http, ICommandAuthor authors, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Site staff ask the protocol");
        }

        ProtocolAssistant assistant;
        try
        {
            assistant = http.RequestServices.GetRequiredService<ProtocolAssistant>(); // builds the corpus on first use
        }
        catch (Exception e) when (e is CorpusRejectedException or InvalidOperationException or TypeInitializationException)
        {
            // A corpus that fails to load is "unavailable", like a provider outage; the nurse uses the printed chart.
            return TypedResults.Ok(new ProtocolReply(Guid.Empty, ProtocolOutcomes.Unavailable, null, [], ProtocolMessages.Unavailable, null, false, ""));
        }

        ProtocolReply reply;
        try
        {
            reply = await assistant.AskAsync(new AiCaller(author.StaffId, author.SiteId), body.Question, cancel);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A database or provider fault is a message, never a 500 (ADR 0031): the nurse uses the printed chart.
            return TypedResults.Ok(new ProtocolReply(Guid.Empty, ProtocolOutcomes.Unavailable, null, [], ProtocolMessages.Unavailable, null, false, ""));
        }

        return reply.Outcome == ProtocolOutcomes.InvalidQuestion
            ? Problems.Result(StatusCodes.Status400BadRequest, "invalid_question", ProtocolMessages.InvalidQuestion)
            : TypedResults.Ok(reply);
    }
}
