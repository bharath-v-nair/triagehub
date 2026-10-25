using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

public static class PlatformRegistration
{
    /// <summary>
    /// Clock, ids, actor, audit writer, outbox and its dispatcher, problem details, and the <c>platform</c> schema
    /// (review N6). Tests register their own <see cref="TimeProvider"/> or <see cref="IIdGenerator"/> first to replace them.
    /// <c>Outbox__Enabled=false</c> stops the background dispatcher (tests run it by hand).
    /// </summary>
    public static IServiceCollection AddPlatform(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IIdGenerator, UuidV7Generator>();
        services.TryAddScoped<RequestActor>();
        services.TryAddScoped<AuditWriter>();
        services.TryAddScoped<Outbox>();
        services.TryAddSingleton<OutboxDispatcher>();
        if (configuration.GetValue("Outbox:Enabled", true))
        {
            services.AddHostedService<OutboxDispatcherService>();
        }

        services.AddModuleDbContext<PlatformDbContext>(PlatformDbContext.Schema);
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier);
        return services;
    }

    /// <summary>RFC 9457 problem details for unhandled exceptions (no exception text) and for empty error responses such as 404.</summary>
    public static IApplicationBuilder UsePlatformErrors(this IApplicationBuilder app) => app.UseExceptionHandler().UseStatusCodePages();
}
