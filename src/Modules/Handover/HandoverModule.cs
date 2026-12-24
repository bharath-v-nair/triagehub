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
    public static IServiceCollection AddHandoverModule(this IServiceCollection services, IConfiguration configuration) =>
        services.AddModuleDbContext<HandoverDbContext>(HandoverDbContext.Schema)
            .AddScoped<PatientFacts>()
            .AddScoped<HandoverLines>()
            .AddScoped<HandoverStore>();

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapHandoverModule(this IEndpointRouteBuilder api)
    {
        HandoverEndpoints.Map(api);
        return api;
    }
}
