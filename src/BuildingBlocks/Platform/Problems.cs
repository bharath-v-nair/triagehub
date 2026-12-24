using Microsoft.AspNetCore.Http;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>RFC 9457 problem responses with a machine-readable <c>code</c>, for the pipeline's own refusals.</summary>
public static class Problems
{
    public static IResult Result(int status, string code, string title) =>
        TypedResults.Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>A refused session from a known device: the kind of device is told too, so the app asks nothing that kind may not read.</summary>
    public static Task WriteAsync(HttpContext context, int status, string code, string title, string? deviceKind) =>
        TypedResults.Problem(statusCode: status, title: title, extensions: deviceKind is null
            ? new Dictionary<string, object?> { ["code"] = code }
            : new Dictionary<string, object?> { ["code"] = code, ["deviceKind"] = deviceKind }).ExecuteAsync(context);

    public static Task WriteAsync(HttpContext context, int status, string code, string title) => Result(status, code, title).ExecuteAsync(context);
}
