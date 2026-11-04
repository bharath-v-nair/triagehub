using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace TriageHub.EhealthStandIn;

public static class StandInProgram
{
    public static Task Main(string[] args) => StandInApp.Build(args).RunAsync();
}

/// <summary>
/// A stand-in for eHealth Kerala, which has APIs but no public specification (ADR 0012). It answers the two calls TriageHub
/// makes, in FHIR R4 shapes: a patient search (POST <c>/fhir/Patient/_search</c>, so the search text stays out of URLs and
/// access logs) and a visit-summary create (POST <c>/fhir/Bundle</c>, idempotent on the bundle's identifier). Its pages show
/// what it received and switch it slow or down for the demo. Synthetic data, in memory, local only.
/// </summary>
public static class StandInApp
{
    private const long MaxBundleBytes = 256 * 1024;
    private static readonly TimeSpan SlowDelay = TimeSpan.FromSeconds(5);

    /// <param name="urls">Where to listen; tests pass a free port (<c>http://127.0.0.1:0</c>).</param>
    public static WebApplication Build(string[] args, string? urls = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        if (urls is not null)
        {
            builder.WebHost.UseUrls(urls);
        }

        builder.Services.AddSingleton<StandInState>().AddSingleton(TimeProvider.System);
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            await next(http);
        });
        app.UseWhen(http => http.Request.Path.StartsWithSegments("/fhir") && http.Request.Method == HttpMethods.Post, fhir => fhir.Use(OutageAsync));

        app.MapGet("/health", () => "Healthy");
        app.MapPost("/fhir/Patient/_search", SearchAsync);
        app.MapPost("/fhir/Bundle", ReceiveAsync);
        app.MapGet("/fhir/Bundle/{id}", (string id, StandInState state) =>
            state.Find(id) is { } summary ? Fhir(StatusCodes.Status200OK, summary.Bundle) : Outcome(StatusCodes.Status404NotFound, "not-found", "No bundle with this id"));
        app.MapGet("/", (HttpContext http, StandInState state, TimeProvider time) =>
            Results.Content(Pages.Home(state, http.Request.Query.ContainsKey("live"), time.GetUtcNow()), "text/html; charset=utf-8"));
        app.MapGet("/patients/{uhid}", (string uhid, StandInState state, TimeProvider time) =>
            Results.Content(Pages.Patient(uhid, state, time.GetUtcNow()), "text/html; charset=utf-8"));
        app.MapPost("/outage", async (HttpContext http, StandInState state) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (!Enum.TryParse<OutageMode>(form["mode"], ignoreCase: true, out var mode) || !Enum.IsDefined(mode))
            {
                return Results.BadRequest("mode is normal, slow or down");
            }

            state.Mode = mode;
            return Results.Redirect("/", permanent: false);
        });
        return app;
    }

    /// <summary>Slow: answers after 5 s (or never, if the caller gives up first). Down: 503, like an outage.</summary>
    private static async Task OutageAsync(HttpContext http, RequestDelegate next)
    {
        var state = http.RequestServices.GetRequiredService<StandInState>();
        if (http.Request.Path.StartsWithSegments("/fhir/Patient"))
        {
            state.CountDirectoryCall(http.Request.Path + http.Request.QueryString);
        }

        switch (state.Mode)
        {
            case OutageMode.Down:
                await Outcome(StatusCodes.Status503ServiceUnavailable, "transient", "eHealth stand-in is switched to down").ExecuteAsync(http);
                return;
            case OutageMode.Slow:
                try
                {
                    await Task.Delay(SlowDelay, http.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                break;
        }

        await next(http);
    }

    private static async Task<IResult> SearchAsync(HttpContext http, TimeProvider time)
    {
        if (!http.Request.HasFormContentType)
        {
            return Outcome(StatusCodes.Status400BadRequest, "invalid", "Send the search as application/x-www-form-urlencoded");
        }

        var text = (await http.Request.ReadFormAsync(http.RequestAborted))["_content"].ToString().Trim();
        if (text.Length is < 3 or > 100)
        {
            return Outcome(StatusCodes.Status400BadRequest, "invalid", "_content needs 3 to 100 characters");
        }

        var now = time.GetUtcNow();
        var entries = SyntheticDirectory.Search(text).Select(p => (JsonNode)new JsonObject { ["resource"] = SyntheticDirectory.Patient(p, now) }).ToArray();
        return Fhir(StatusCodes.Status200OK, new JsonObject { ["resourceType"] = "Bundle", ["type"] = "searchset", ["total"] = entries.Length, ["entry"] = new JsonArray(entries) });
    }

    /// <summary>
    /// Accepts a visit-summary Bundle once per <c>identifier</c> (TriageHub's summary id): 201 the first time, 200 with the
    /// same record on a resend after a lost reply. Every resource must name the same patient by UHID.
    /// </summary>
    private static async Task<IResult> ReceiveAsync(HttpContext http, StandInState state, TimeProvider time)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxBundleBytes;
        }

        JsonObject? bundle;
        try
        {
            bundle = (await JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted)) as JsonObject;
        }
        catch (BadHttpRequestException)
        {
            return Outcome(StatusCodes.Status413PayloadTooLarge, "too-costly", "A visit summary is at most 256 KB");
        }
        catch (JsonException)
        {
            return Outcome(StatusCodes.Status400BadRequest, "structure", "The body is not JSON");
        }

        if (bundle?["resourceType"]?.GetValue<string>() != "Bundle" || Text(bundle["identifier"]?["value"]) is not { Length: > 0 } summaryId)
        {
            return Outcome(StatusCodes.Status400BadRequest, "structure", "Expected a Bundle with an identifier");
        }

        var subjects = (bundle["entry"] as JsonArray ?? []).Select(e => e?["resource"]?["subject"]?["identifier"]).ToList();
        var uhids = subjects.Select(s => Text(s?["system"]) == SyntheticDirectory.UhidSystem ? Text(s?["value"]) : null).Distinct().ToList();
        if (subjects.Count == 0 || uhids is not [{ Length: > 0 } uhid])
        {
            return Outcome(StatusCodes.Status422UnprocessableEntity, "business-rule", "Every resource must name the same patient by UHID");
        }

        var (summary, created) = state.Receive(summaryId, uhid, bundle, time.GetUtcNow());
        return created ? Fhir(StatusCodes.Status201Created, summary.Bundle, $"/fhir/Bundle/{summary.Id}") : Fhir(StatusCodes.Status200OK, summary.Bundle);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static IResult Fhir(int status, JsonNode body, string? location = null) => new FhirResult(status, body, location);

    private static IResult Outcome(int status, string code, string text) => Fhir(status, new JsonObject
    {
        ["resourceType"] = "OperationOutcome",
        ["issue"] = new JsonArray(new JsonObject { ["severity"] = "error", ["code"] = code, ["diagnostics"] = text }),
    });

    private sealed class FhirResult(int status, JsonNode body, string? location) : IResult
    {
        public Task ExecuteAsync(HttpContext http)
        {
            http.Response.StatusCode = status;
            if (location is not null)
            {
                http.Response.Headers.Location = location;
            }

            http.Response.ContentType = "application/fhir+json; charset=utf-8";
            return http.Response.WriteAsync(body.ToJsonString(), http.RequestAborted);
        }
    }
}
