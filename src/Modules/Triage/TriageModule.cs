using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TriageHub.Modules.Triage;

/// <summary>Triage: triages, overrides, dispositions, arrival state (schema "triage").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class TriageModule
{
    public static IServiceCollection AddTriageModule(this IServiceCollection services, IConfiguration configuration) => services;

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapTriageModule(this IEndpointRouteBuilder api) => api;
}
