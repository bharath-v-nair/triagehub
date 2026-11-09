using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.Modules.Ops.Internal;

namespace TriageHub.Modules.Ops;

/// <summary>Ops: health, metrics, device last-seen.</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class OpsModule
{
    private const string ReadyTag = "ready";

    public static IServiceCollection AddOpsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(provider => new LiveDatabaseProbe(
            provider.GetRequiredService<IConfiguration>().GetConnectionString("Live")));
        services.AddSingleton<RequestStats>().AddSingleton<PlatformProbe>();
        services.AddHealthChecks()
            .AddCheck<LiveDatabaseHealthCheck>("live-database", tags: [ReadyTag], timeout: TimeSpan.FromSeconds(3));
        return services;
    }

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapOpsModule(this IEndpointRouteBuilder api)
    {
        OpsEndpoints.Map(api);
        return api;
    }

    /// <summary>Times every API call for the ops view (S7). Place before the platform error handler, so it sees the final status code.</summary>
    public static IApplicationBuilder UseRequestStats(this IApplicationBuilder app) => app.Use(RequestStatsMiddleware.InvokeAsync);

    /// <summary>
    /// <c>/health/live</c> runs no checks and never touches the database (keep-warm pings);
    /// <c>/health/ready</c> needs the live database. Both answer only Healthy or Unhealthy.
    /// </summary>
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadyTag) });
        return app;
    }
}
