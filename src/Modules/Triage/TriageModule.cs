using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Triage.Contracts;
using TriageHub.Modules.Triage.Internal;

namespace TriageHub.Modules.Triage;

/// <summary>Triage: triages, overrides, dispositions, arrival state, the doctor's assessments, treatment entries and MLC events, previous visits and the eHealth visit summary's content (schema "triage").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class TriageModule
{
    public static IServiceCollection AddTriageModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<TriageDbContext>(TriageDbContext.Schema).AddScoped<StubMerge>().AddScoped<IOutboxHandler, StubMergeHandler>()
            .AddScoped<IOutboxHandler, MlcRaisedAtRegistrationHandler>()
            .AddScoped<IOutboxHandler, VisitSummaryHandler>()
            .AddSingleton<IRetriageDueChecker, RetriageDueChecker>()
            .AddScoped<IOpenArrivals, OpenArrivals>()
            .AddScoped<ITriageCounts, TriageCounts>()
            .AddScoped<ILoweringCounts, LoweringCounts>()
            .AddScoped<IArrivalTimings, ArrivalTimings>();
        if (RetriageDueCheckerService.Enabled(configuration))
        {
            services.AddHostedService<RetriageDueCheckerService>();
        }

        return services;
    }

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapTriageModule(this IEndpointRouteBuilder api)
    {
        TriageEndpoints.Map(api);
        return api;
    }
}
