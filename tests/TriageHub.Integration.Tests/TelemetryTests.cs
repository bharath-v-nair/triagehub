using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace TriageHub.Integration.Tests;

public class TelemetryTests
{
    [Fact]
    public async Task Every_response_carries_a_traceparent()
    {
        await using var api = new ApiFactory(ApiFactory.UnreachableDatabase);

        var response = await api.CreateClient().GetAsync("/api/v1/not-a-route", TestContext.Current.CancellationToken);

        var traceparent = Assert.Single(response.Headers.GetValues("traceparent"));
        // The last digit is two flags of W3C Trace Context: 1 = sampled, 2 = the trace id is random (sent since DiagnosticSource 11).
        Assert.Matches("^00-[0-9a-f]{32}-[0-9a-f]{16}-0[0-3]$", traceparent);
    }

    [Fact]
    public async Task An_incoming_trace_is_continued()
    {
        const string traceId = "4bf92f3577b34da6a3ce929d0e0e4736";
        await using var api = new ApiFactory(ApiFactory.UnreachableDatabase);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("traceparent", $"00-{traceId}-00f067aa0ba902b7-01");

        var response = await api.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        Assert.StartsWith($"00-{traceId}-", Assert.Single(response.Headers.GetValues("traceparent")));
    }

    [Fact]
    public async Task Tracing_and_metrics_are_registered()
    {
        await using var api = new ApiFactory(ApiFactory.UnreachableDatabase);

        Assert.NotNull(api.Services.GetService<TracerProvider>());
        Assert.NotNull(api.Services.GetService<MeterProvider>());
    }
}
