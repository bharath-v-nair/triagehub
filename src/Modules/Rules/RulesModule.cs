using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Rules.Contracts;
using TriageHub.Modules.Rules.Internal;

namespace TriageHub.Modules.Rules;

/// <summary>Rules: rule sets, versions, golden cases, the rule evaluator (schema "rules").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class RulesModule
{
    public static IServiceCollection AddRulesModule(this IServiceCollection services, IConfiguration configuration) => services
        .AddSingleton<IRuleEvaluator, JintRuleEvaluator>()
        .AddModuleDbContext<RulesDbContext>(RulesDbContext.Schema)
        .AddScoped<IRuleVersions>(provider => provider.GetRequiredService<RulesDbContext>());

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapRulesModule(this IEndpointRouteBuilder api)
    {
        ActiveRuleEndpoint.Map(api);
        WorkbenchEndpoints.Map(api);
        return api;
    }
}
