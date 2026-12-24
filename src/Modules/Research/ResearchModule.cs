using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Research.Internal;

namespace TriageHub.Modules.Research;

/// <summary>
/// Research data (ADR 0033): the de-identified copy of all seven sites that the data analyst and the biostatistician work on.
/// No other module depends on this one, and it never writes a clinical table. From trial control it asks only the paper periods.
/// </summary>
/// <remarks>Everything stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class ResearchModule
{
    public static IServiceCollection AddResearchModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<ResearchDbContext>(ResearchDbContext.Schema)
            .AddSingleton<ReportingCopy>();
        if (configuration.GetValue("ResearchCopy:Enabled", true))
        {
            services.AddHostedService<NightlyRefresh>();
        }

        return services;
    }

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapResearchModule(this IEndpointRouteBuilder api)
    {
        CopyEndpoints.Map(api);
        QualityEndpoints.Map(api);
        QueryEndpoints.Map(api);
        FreezeEndpoints.Map(api);
        ResultsEndpoints.Map(api);
        return api;
    }
}
