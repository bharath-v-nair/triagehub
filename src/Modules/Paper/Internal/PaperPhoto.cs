using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Trial.Contracts;

namespace TriageHub.Modules.Paper.Internal;

/// <param name="CallId">For the suggestion ledger, and stored with the first entry of the form.</param>
/// <param name="Outcome"><c>read</c>, <c>nothing</c>, <c>off</c>, <c>over_budget</c> or <c>unavailable</c>.</param>
/// <param name="Proposals">What the model read. None is in the form before the person confirms it.</param>
/// <param name="Boxes">Boxes that look ticked, each confirmed as well.</param>
/// <param name="Unreadable">Fields with writing that was not read: they stay empty and are marked.</param>
/// <param name="UnsureBoxes">Boxes that the person must look at.</param>
internal sealed record PhotoReply(
    Guid CallId, string Outcome, IReadOnlyList<PhotoValue> Proposals, IReadOnlyList<string> Boxes, IReadOnlyList<string> Unreadable, IReadOnlyList<string> UnsureBoxes);

/// <param name="Value">As written on the paper: <c>2026-08-03</c>, <c>10:12</c>, <c>98.6</c>.</param>
/// <param name="Unit">Only for the age (<c>years</c>, <c>months</c>) and the temperature (<c>C</c>, <c>F</c>).</param>
internal sealed record PhotoValue(string Field, string Value, string? Unit);

/// <summary>
/// <c>POST /api/v1/paper/photo/read</c> (ADR 0051): a photo of a paper form to proposals. Nothing is stored, neither the photo nor
/// a value. The written zone is not read: the person takes it from the paper.
/// </summary>
internal static partial class PaperPhoto
{
    /// <summary>As base64 it stays under the 1 MB that the web server in front accepts.</summary>
    public const int MaxBytes = 700_000;

    /// <summary>In the order of the paper.</summary>
    public static readonly string[] Fields =
        ["day", "examinedAt", "age", "sex", "respiratoryRate", "spo2", "heartRate", "systolicBp", "diastolicBp", "avpu", "gcs", "singleBreathCount", "temperature", "grbsMgDl"];

    /// <param name="Photo">A JPEG, base64 in JSON.</param>
    internal sealed record PhotoBody(byte[]? Photo);

    public static void Map(IEndpointRouteBuilder forms) => forms.MapPost("/paper/photo/read", ReadAsync).AllowWithoutIdempotencyKey()
        .WithMetadata(new RequestSizeLimitAttribute(MaxBytes * 3 / 2));

    private static async Task<IResult> ReadAsync(PhotoBody body, HttpContext http, ICommandAuthor authors, IAiGateway gateway, IPaperPeriods periods,
        RequestTransaction transaction, CancellationToken cancel)
    {
        if (PaperEndpoints.Author(http, authors) is not { } author)
        {
            return PaperEndpoints.Forbidden();
        }

        if (Problem(body.Photo) is { } problem)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_photo", problem);
        }

        try
        {
            var period = await periods.ForSiteAsync(author.SiteId, cancel);
            // The model may take a minute, and holds no connection.
            await transaction.CommitAndReleaseAsync(cancel);
            var request = new AiRequest(AiFeatures.PaperPhoto, "One form, in the photo.", new AiCaller(author.StaffId, author.SiteId))
            {
                InputLabel = "Paper form",
                Photo = body.Photo,
            };
            return TypedResults.Ok(Reply(await gateway.SuggestAsync(request, cancel), day => period?.Has(day) == true));
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            // The empty form is there: the reader is a help, never a need.
            return TypedResults.Ok(Nothing(Guid.Empty, "unavailable"));
        }
    }

    /// <summary>What is wrong with the picture, or null.</summary>
    internal static string? Problem(byte[]? photo)
    {
        if (photo is null || photo.Length < 4 || photo.Length > MaxBytes || photo[0] != 0xFF || photo[1] != 0xD8)
        {
            return $"Send one JPEG photo of at most {MaxBytes / 1000} KB";
        }

        // The segments before the picture itself. The browser draws a new picture, so a camera's own data (place, time, device), a comment
        // or a second small picture is a sign that this was skipped. Only the plain JFIF header may stand there beside the tables.
        var i = 2;
        while (i + 4 <= photo.Length && photo[i] == 0xFF && photo[i + 1] != 0xDA)
        {
            var (marker, length) = (photo[i + 1], (photo[i + 2] << 8) + photo[i + 3]);
            if (marker is (> 0xE0 and <= 0xEF) or 0xFE || (marker == 0xE0 && length != 16))
            {
                return "The photo still holds the camera's data";
            }

            if (length < 2)
            {
                break;
            }

            i += 2 + length;
        }

        if (i + 4 > photo.Length || photo[i] != 0xFF || photo[i + 1] != 0xDA)
        {
            return "This is no JPEG that can be read";
        }

        return null;
    }

    internal static PhotoReply Reply(AiResult result, Func<DateOnly, bool> inPeriod)
    {
        if (result.Outcome != AiOutcome.Suggested)
        {
            return Nothing(result.CallId, result.Outcome switch { AiOutcome.Off => "off", AiOutcome.OverBudget => "over_budget", _ => "unavailable" });
        }

        var answer = result.Fields!;
        var unreadable = Texts(answer, "unreadable").ToHashSet();
        var unsure = Texts(answer, "unsureBoxes").ToHashSet();
        List<PhotoValue> proposals = [];
        foreach (var field in Fields.Where(f => !unreadable.Contains(f) && answer[f] is not null))
        {
            var value = new PhotoValue(field, answer[field]!.ToString(), field is "age" or "temperature" ? answer[field + "Unit"]?.ToString() : null);
            if (Fits(value, inPeriod))
            {
                proposals.Add(value);
            }
            else
            {
                unreadable.Add(field);
            }
        }

        // In the order of the paper, each box once, and doubt wins over a tick.
        List<string> boxes = [.. Texts(answer, "ticked").Where(b => !unsure.Contains(b)).Distinct()];
        var any = proposals.Count + boxes.Count + unreadable.Count + unsure.Count > 0;
        return new PhotoReply(result.CallId, any ? "read" : "nothing", proposals, boxes, [.. Fields.Where(unreadable.Contains)], [.. unsure]);
    }

    /// <summary>What the schema cannot say: a real date in the hospital's paper period, a real time, and a unit where one is needed.</summary>
    private static bool Fits(PhotoValue v, Func<DateOnly, bool> inPeriod) => v.Field switch
    {
        "day" => DateOnly.TryParseExact(v.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && inPeriod(day),
        "examinedAt" => Clock().IsMatch(v.Value),
        "age" => v.Unit is not null,
        "temperature" => decimal.Parse(v.Value, CultureInfo.InvariantCulture) is var t && v.Unit switch { "C" => t <= 45, "F" => t >= 77, _ => false },
        _ => true,
    };

    private static IEnumerable<string> Texts(JsonObject answer, string list) => (answer[list] as JsonArray ?? []).Select(n => n!.GetValue<string>());

    private static PhotoReply Nothing(Guid callId, string outcome) => new(callId, outcome, [], [], [], []);

    [GeneratedRegex("^([01][0-9]|2[0-3]):[0-5][0-9]$")]
    private static partial Regex Clock();
}
