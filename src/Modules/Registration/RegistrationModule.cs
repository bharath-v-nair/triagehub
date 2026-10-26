using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Registration.Internal;

namespace TriageHub.Modules.Registration;

/// <summary>Registration: patients, arrivals, tokens (schema "registration").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class RegistrationModule
{
    public static IServiceCollection AddRegistrationModule(this IServiceCollection services, IConfiguration configuration) =>
        services.AddModuleDbContext<RegistrationDbContext>(RegistrationDbContext.Schema).AddScoped<IArrivals, ArrivalDirectory>();

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapRegistrationModule(this IEndpointRouteBuilder api)
    {
        ArrivalEndpoints.Map(api);
        return api;
    }
}
