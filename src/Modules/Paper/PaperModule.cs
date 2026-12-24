using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Paper.Internal;

namespace TriageHub.Modules.Paper;

/// <summary>The paper triage forms of the control period (ADR 0045), kept apart from arrivals so that none reaches a live screen.</summary>
/// <remarks>Everything stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class PaperModule
{
    public static IServiceCollection AddPaperModule(this IServiceCollection services, IConfiguration configuration) =>
        services.AddModuleDbContext<PaperDbContext>(PaperDbContext.Schema)
            .AddScoped<PaperStore>()
            .AddScoped<PaperRules>();

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapPaperModule(this IEndpointRouteBuilder api)
    {
        PaperEndpoints.Map(api);
        return api;
    }
}
