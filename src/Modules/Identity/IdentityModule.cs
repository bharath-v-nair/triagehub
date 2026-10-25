using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Identity.Internal;

namespace TriageHub.Modules.Identity;

/// <summary>Identity and Devices: staff, roles, devices, device sessions, PINs, display pairing (schema "identity").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration) =>
        services.AddModuleDbContext<IdentityDbContext>(IdentityDbContext.Schema);

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapIdentityModule(this IEndpointRouteBuilder api) => api;
}
