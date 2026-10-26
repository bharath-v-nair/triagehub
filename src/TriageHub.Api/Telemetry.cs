using System.Diagnostics;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace TriageHub.Api;

/// <summary>
/// OpenTelemetry traces, metrics and logs (ADR 0002, LLD §7). Exported over OTLP only when
/// <c>Telemetry__OtlpEndpoint</c> is set. Logs carry ids, never names or UHIDs (N23).
/// </summary>
internal static class Telemetry
{
    public const string ServiceName = "triagehub-api";

    /// <summary>Module activity sources and meters are named <c>TriageHub.&lt;Module&gt;</c>.</summary>
    private const string SourcePattern = "TriageHub.*";

    public static WebApplicationBuilder AddTelemetry(this WebApplicationBuilder builder)
    {
        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(ServiceName))
            .WithTracing(tracing => tracing
                .AddSource(SourcePattern)
                .AddAspNetCoreInstrumentation(options => options.EnrichWithHttpResponse = (activity, _) => activity.SetTag("url.query", "[redacted]"))
                .AddHttpClientInstrumentation()
                .AddNpgsql())
            .WithMetrics(metrics => metrics
                .AddMeter(SourcePattern)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation())
            .WithLogging();

        var endpoint = builder.Configuration["Telemetry:OtlpEndpoint"];
        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            otel.UseOtlpExporter(OpenTelemetry.Exporter.OtlpExportProtocol.Grpc, new Uri(endpoint));
        }

        return builder;
    }

    /// <summary>Returns the request's trace context in a <c>traceparent</c> response header.</summary>
    public static IApplicationBuilder UseTraceparentResponseHeader(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                if (Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity)
                {
                    context.Response.Headers["traceparent"] = activity.Id;
                }

                return Task.CompletedTask;
            });
            return next(context);
        });
}
