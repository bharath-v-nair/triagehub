using System.Text.Json;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Api;

/// <summary>
/// Only with <c>Demo:Enabled</c> (the open hosted demo, ADR 0028). Anyone can type into the app, and what they type shows on the
/// boards and the waiting-room TV, so a written JSON request may carry only short plain text: no string over
/// <c>Demo:MaxTextLength</c> (default 120) characters, none with markup characters or control characters, and a body of at most
/// 16 KB. Otherwise 422 (413 for the size). One exception: the photo of a paper form (ADR 0051), whose endpoint takes a JPEG and
/// nothing else, has its own size limit, and shows nothing that was typed. Reads are never touched. Not a content filter: short rude words pass; the boards
/// drop a patient after 24 h and the runbook has the purge.
/// </summary>
internal static class DemoInputGuard
{
    private const int MaxBodyBytes = 16 * 1024;
    private const string Photo = "/api/v1/paper/photo/read";

    public static IApplicationBuilder UseDemoInputGuard(this WebApplication app)
    {
        if (!app.Configuration.GetValue("Demo:Enabled", false))
        {
            return app;
        }

        var maxText = app.Configuration.GetValue("Demo:MaxTextLength", 120);
        return app.Use(async (context, next) =>
        {
            var request = context.Request;
            var writes = HttpMethods.IsPost(request.Method) || HttpMethods.IsPut(request.Method) || HttpMethods.IsPatch(request.Method);
            if (!writes || request.Path.Equals(Photo, StringComparison.OrdinalIgnoreCase) || !request.Path.StartsWithSegments("/api") || request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true)
            {
                await next();
                return;
            }

            if (request.ContentLength > MaxBodyBytes)
            {
                await Problems.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "demo_body_too_large", "The demo accepts small requests only");
                return;
            }

            request.EnableBuffering();
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            int read;
            while ((read = await request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxBodyBytes)
                {
                    await Problems.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, "demo_body_too_large", "The demo accepts small requests only");
                    return;
                }
            }

            request.Body.Position = 0;
            if (buffer.Length > 0 && !IsPlainText(buffer.ToArray(), maxText))
            {
                await Problems.WriteAsync(context, StatusCodes.Status422UnprocessableEntity, "demo_text_not_allowed", $"The demo takes plain text up to {maxText} characters, without < or >");
                return;
            }

            await next();
        });
    }

    /// <summary>True when every string in the JSON is short plain text. Bad JSON passes: the endpoint's own binding answers it.</summary>
    internal static bool IsPlainText(byte[] json, int maxText)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            return Walk(document.RootElement, maxText);
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static bool Walk(JsonElement element, int maxText) => element.ValueKind switch
    {
        JsonValueKind.String => Clean(element.GetString() ?? "", maxText),
        JsonValueKind.Array => element.EnumerateArray().All(e => Walk(e, maxText)),
        JsonValueKind.Object => element.EnumerateObject().All(p => Clean(p.Name, maxText) && Walk(p.Value, maxText)),
        _ => true,
    };

    private static bool Clean(string text, int maxText) =>
        text.Length <= maxText && !text.Any(c => c is '<' or '>' || (char.IsControl(c) && c is not ('\n' or '\t')));
}
