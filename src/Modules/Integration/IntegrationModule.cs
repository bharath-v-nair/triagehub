using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Integration.Contracts;
using TriageHub.Modules.Integration.Internal;

namespace TriageHub.Modules.Integration;

/// <summary>Integration: the eHealth adapters (patient directory, visit summary; fakes in Phase 1) and the summary queue (schema "integration").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class IntegrationModule
{
    public static IServiceCollection AddIntegrationModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<IntegrationDbContext>(IntegrationDbContext.Schema)
            .AddSingleton<IPatientDirectory, FakePatientDirectory>()
            .AddSingleton<IEhealthVisitSummary, FakeEhealthVisitSummary>()
            .AddScoped<IEhealthVisitSummaries, EhealthVisitSummaries>()
            .AddSingleton<IEhealthSummarySender, EhealthSummarySender>();
        if (EhealthSummarySenderService.Enabled(configuration))
        {
            services.AddHostedService<EhealthSummarySenderService>();
        }

        return services;
    }

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapIntegrationModule(this IEndpointRouteBuilder api)
    {
        EhealthSummaryEndpoints.Map(api);
        return api;
    }
}
