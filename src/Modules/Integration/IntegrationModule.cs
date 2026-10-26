using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.Modules.Integration.Contracts;
using TriageHub.Modules.Integration.Internal;

namespace TriageHub.Modules.Integration;

/// <summary>Integration: the patient directory adapter (fake in Phase 1) (schema "integration").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class IntegrationModule
{
    public static IServiceCollection AddIntegrationModule(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton<IPatientDirectory, FakePatientDirectory>();

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapIntegrationModule(this IEndpointRouteBuilder api) => api;
}
