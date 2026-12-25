using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Trial.Internal;

namespace TriageHub.Modules.Trial;

/// <summary>Trial: sites, site mode, stepped-wedge schedule (schema "trial").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class TrialModule
{
    public static IServiceCollection AddTrialModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<TrialDbContext>(TrialDbContext.Schema)
            .AddScoped<Contracts.ISiteDirectory, SiteDirectory>()
            .AddScoped<Contracts.IPaperPeriods, PaperPeriods>()
            .AddSingleton<PublicFigures>()
            .AddSingleton<DailyTotals>();
        if (configuration.GetValue("DailyTotals:Enabled", true))
        {
            services.AddSingleton<Contracts.IDailyTotals>(s => s.GetRequiredService<DailyTotals>()).AddHostedService<NightlyTotals>();
        }
        else
        {
            services.AddSingleton<Contracts.IDailyTotals, NoDailyTotals>();
        }

        return services;
    }

    /// <param name="app">The application itself, not the <c>/api/v1</c> group.</param>
    public static void MapPublicFigures(this IEndpointRouteBuilder app) => PublicFigures.Map(app);

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapTrialModule(this IEndpointRouteBuilder api)
    {
        OverviewEndpoints.Map(api);
        ControlEndpoints.Map(api);
        SiteEndpoints.Map(api);
        Internal.Practice.PracticeEndpoints.Map(api);
        Internal.Readiness.ReadinessEndpoints.Map(api);
        return api;
    }
}
