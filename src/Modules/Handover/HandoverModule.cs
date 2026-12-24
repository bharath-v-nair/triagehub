using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Handover.Internal;

namespace TriageHub.Modules.Handover;

/// <summary>Shift handover (ADR 0044): the checklist of every open patient, approved by a person. No other module depends on this one.</summary>
/// <remarks>Everything stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class HandoverModule
{
    public static IServiceCollection AddHandoverModule(this IServiceCollection services, IConfiguration configuration)
    {
        if (McpDoor.Enabled(configuration))
        {
            McpDoor.Add(services);
        }

        return services.AddModuleDbContext<HandoverDbContext>(HandoverDbContext.Schema)
            .AddScoped<PatientFacts>()
            .AddScoped<HandoverLines>()
            .AddScoped<HandoverStore>();
    }

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapHandoverModule(this IEndpointRouteBuilder api)
    {
        HandoverEndpoints.Map(api);
        if (McpDoor.Enabled(api.ServiceProvider.GetRequiredService<IConfiguration>()))
        {
            McpDoor.MapToken(api);
        }

        return api;
    }

    /// <summary><c>/mcp</c> for an AI client, outside <c>/api/v1</c>: it takes a tool token and no cookie (ADR 0044 §9).</summary>
    public static IEndpointRouteBuilder MapHandoverMcp(this IEndpointRouteBuilder app)
    {
        if (McpDoor.Enabled(app.ServiceProvider.GetRequiredService<IConfiguration>()))
        {
            McpDoor.MapServer(app);
        }

        return app;
    }
}
