using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;

namespace TriageHub.Modules.Ai.Voice;

/// <param name="CallId">For the suggestion ledger: the screen reports what the nurse did with each value.</param>
/// <param name="Outcome"><c>read</c>, <c>nothing</c> (no value passed), <c>off</c>, <c>over_budget</c> or <c>unavailable</c>.</param>
/// <param name="Values">Values that passed the check. None is in the form before the nurse confirms it.</param>
/// <param name="Refused">Signs that stay empty, each with a code for the reason.</param>
internal sealed record VoiceReply(Guid CallId, string Outcome, IReadOnlyList<VoiceValue> Values, IReadOnlyList<VoiceRefusal> Refused);

internal sealed record VoiceValue(string Sign, string Value, string? Unit, string Heard, string? Note, string? SoundsLike);

internal sealed record VoiceRefusal(string Sign, string Problem);

/// <summary>
/// <c>POST /api/v1/ai/voice/read</c> (ADR 0048): the text of what a nurse said to values that code has checked. It stores
/// neither the text nor a value, so asking twice simply asks twice and no idempotency key is needed.
/// </summary>
internal static class VoiceEndpoints
{
    public const int MaxChars = 600;

    internal sealed record ReadBody(string? Transcript);

    public static void Map(IEndpointRouteBuilder api) => api.MapPost("/ai/voice/read", ReadAsync).AllowWithoutIdempotencyKey();

    private static async Task<IResult> ReadAsync(ReadBody body, HttpContext http, ICommandAuthor authors, IAiGateway gateway, CancellationToken cancel)
    {
        if (authors.Resolve(http) is not { } author)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Site staff read vital signs from speech");
        }

        var transcript = body.Transcript?.Trim() ?? "";
        if (transcript.Length is 0 or > MaxChars)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_transcript", $"Say or type up to {MaxChars} characters");
        }

        try
        {
            var result = await gateway.SuggestAsync(new AiRequest(AiFeatures.VoiceVitals, transcript, new AiCaller(author.StaffId, author.SiteId)), cancel);
            return TypedResults.Ok(Reply(transcript, result));
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            // Never a 500: the nurse types the values and triage goes on.
            return TypedResults.Ok(new VoiceReply(Guid.Empty, "unavailable", [], []));
        }
    }

    internal static VoiceReply Reply(string transcript, AiResult result)
    {
        if (result.Outcome != AiOutcome.Suggested)
        {
            return new VoiceReply(result.CallId, result.Outcome switch { AiOutcome.Off => "off", AiOutcome.OverBudget => "over_budget", _ => "unavailable" }, [], []);
        }

        var heard = result.Fields!.Select(f => new HeardVital(f.Key, f.Value!["value"]!.ToString(), f.Value["heard"]!.GetValue<string>())).ToList();
        var check = VitalsCheck.Check(transcript, heard);
        List<VoiceValue> values = [.. check.Where(c => c.Problem is null).Select(c => new VoiceValue(c.Sign, c.Value!, c.Unit, c.Heard!, c.Note, c.SoundsLike))];
        return new VoiceReply(result.CallId, values.Count > 0 ? "read" : "nothing", values, [.. check.Where(c => c.Problem is not null).Select(c => new VoiceRefusal(c.Sign, c.Problem!))]);
    }
}
