using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Reporting.Internal;

namespace TriageHub.Modules.Reporting;

/// <summary>Reporting (ADR 0039): figures about a hospital's ED, read across modules. No other module depends on this one.</summary>
/// <remarks>Everything stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class ReportingModule
{
    public static IServiceCollection AddReportingModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<ReportingDbContext>(ReportingDbContext.Schema)
            .AddSingleton<ReportMaker>()
            .AddSingleton<SafetyFinder>();
        if (configuration.GetValue("Reports:Enabled", true))
        {
            services.AddHostedService<MorningReports>();
        }

        if (configuration.GetValue("Safety:Enabled", true))
        {
            services.AddHostedService<HourlySafetyLook>();
        }

        return services;
    }

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapReportingModule(this IEndpointRouteBuilder api)
    {
        HospitalEndpoints.Map(api);
        ReportEndpoints.Map(api);
        SafetyEndpoints.Map(api);
        TimelineEndpoints.Map(api);
        AuditSearchEndpoints.Map(api);
        return api;
    }
}
