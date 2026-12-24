using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Audit.Contracts;
using TriageHub.Modules.Audit.Internal;

namespace TriageHub.Modules.Audit;

/// <summary>Audit: insert-only audit rows (schema "audit") and the hash chain over them (ADR 0038).</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class AuditModule
{
    public static IServiceCollection AddAuditModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<AuditChain>().AddSingleton<IAuditChain>(provider => provider.GetRequiredService<AuditChain>());
        if (AuditChainService.Enabled(configuration))
        {
            services.AddHostedService<AuditChainService>();
        }

        return services.AddModuleDbContext<AuditDbContext>(AuditDbContext.Schema);
    }

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapAuditModule(this IEndpointRouteBuilder api) => api;
}
