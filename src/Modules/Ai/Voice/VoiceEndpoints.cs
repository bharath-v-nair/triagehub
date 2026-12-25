using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Modules.Ai.Voice;

/// <param name="CallId">For the suggestion ledger: the screen reports what the nurse did with each value.</param>
/// <param name="Outcome"><c>read</c>, <c>nothing</c> (no value passed), <c>off</c>, <c>over_budget</c> or <c>unavailable</c>.</param>
/// <param name="ReadBy"><c>rules</c>: the reader in code, the default. <c>model</c>: a model proposed and code checked. <c>rules_fallback</c>: the model was asked and gave no answer, so the reader in code read alone.</param>
/// <param name="Values">Values that passed the check. None is in the form before the nurse confirms it.</param>
/// <param name="Refused">Signs that stay empty, each with a code for the reason.</param>
internal sealed record VoiceReply(Guid CallId, string Outcome, string ReadBy, IReadOnlyList<VoiceValue> Values, IReadOnlyList<VoiceRefusal> Refused);

internal sealed record VoiceValue(string Sign, string Value, string? Unit, string Heard, string? Note, string? SoundsLike);

internal sealed record VoiceRefusal(string Sign, string Problem);

/// <summary>
/// <c>POST /api/v1/ai/voice/read</c> (ADR 0048): the text of what a nurse said to values that code has checked. It stores
/// neither the text nor a value, so asking twice simply asks twice and no idempotency key is needed.
/// </summary>
internal static class VoiceEndpoints
{
    public const int MaxChars = 600;

    /// <summary>The sentences of the demo; the rules read each one, and each has a recorded answer for the model reader.</summary>
    public static readonly string[] Examples =
    [
        "Pulse one twelve, BP one forty over ninety, saturation ninety four percent, temperature 100.8, patient is alert",
        "പൾസ് തൊണ്ണൂറ്റെട്ട്, ബിപി നൂറ്റിയിരുപത് ബൈ എൺപത്, saturation തൊണ്ണൂറ്റിയേഴ്",
        "Pulse 98, no, 89, respiratory rate 22, pain score 6 out of 10",
        "BP was 180 over 110 yesterday, now pulse 84, sugar 146",
    ];

    internal sealed record ReadBody(string? Transcript);

    public static void Map(IEndpointRouteBuilder api) => api.MapPost("/ai/voice/read", ReadAsync).AllowWithoutIdempotencyKey();

    private static async Task<IResult> ReadAsync(ReadBody body, HttpContext http, ICommandAuthor authors, IAiGateway gateway, IFeatureSwitches switches, AiOptions options, CancellationToken cancel)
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

        var caller = new AiCaller(author.StaffId, author.SiteId);
        return TypedResults.Ok(await AnswerAsync(transcript,
            async () => options.Mode != AiMode.Off && await switches.IsOnAsync(caller.SiteId, AiFeatures.VoiceVitals, cancel),
            options.VoiceModel ? () => gateway.SuggestAsync(new AiRequest(AiFeatures.VoiceVitals, transcript, caller), cancel) : null, cancel));
    }

    /// <summary>
    /// Never a 500: triage goes on. The rules read alone only when the switch was seen to be on: a fault while it is off, or
    /// while nobody knows, gives no value.
    /// </summary>
    /// <param name="ask">Asks the model; null when the model reader is off.</param>
    internal static async Task<VoiceReply> AnswerAsync(string transcript, Func<Task<bool>> isOn, Func<Task<AiResult>>? ask, CancellationToken cancel)
    {
        bool? on = null;
        try
        {
            on = await isOn();
            if (ask is null)
            {
                return on.Value ? ByRules(transcript, "nothing", "rules") : Off(Guid.Empty);
            }

            return Reply(transcript, await ask());
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            return on switch
            {
                true => ByRules(transcript, "unavailable"),
                false => Off(Guid.Empty),
                null => new VoiceReply(Guid.Empty, "unavailable", "rules", [], []),
            };
        }
    }

    private static VoiceReply Off(Guid callId) => new(callId, "off", "rules", [], []);

    internal static VoiceReply Reply(string transcript, AiResult result)
    {
        if (result.Outcome == AiOutcome.Off)
        {
            // Off is off: a hospital that stopped voice entry gets no values from the rules either.
            return Off(result.CallId);
        }

        if (result.Outcome != AiOutcome.Suggested)
        {
            return ByRules(transcript, result.Outcome == AiOutcome.OverBudget ? "over_budget" : "unavailable");
        }

        var heard = result.Fields!.Select(f => new HeardVital(f.Key, f.Value!["value"]!.ToString(), f.Value["heard"]!.GetValue<string>())).ToList();
        return Checked(result.CallId, "nothing", "model", VitalsCheck.Check(transcript, heard));
    }

    /// <summary>The strict reader reads alone, with the same checks; nothing was suggested by AI, so there is no call to review.</summary>
    private static VoiceReply ByRules(string transcript, string outcome, string readBy = "rules_fallback") => Checked(Guid.Empty, outcome, readBy, VitalsCheck.CheckAlone(transcript));

    private static VoiceReply Checked(Guid callId, string empty, string readBy, IReadOnlyList<CheckedVital> check)
    {
        List<VoiceValue> values = [.. check.Where(c => c.Problem is null).Select(c => new VoiceValue(c.Sign, c.Value!, c.Unit, c.Heard!, c.Note, c.SoundsLike))];
        return new VoiceReply(callId, values.Count > 0 ? "read" : empty, readBy, values, [.. check.Where(c => c.Problem is not null).Select(c => new VoiceRefusal(c.Sign, c.Problem!))]);
    }
}
