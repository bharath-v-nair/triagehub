using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Modules.Ai;

/// <summary>
/// AI platform (ADR 0029): one gateway for every model call, behind Microsoft.Extensions.AI <c>IChatClient</c>.
/// The triage rules and the Triage module never reference this module (architecture test): AI never sets a zone.
/// </summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class AiModule
{
    public static IServiceCollection AddAiModule(this IServiceCollection services, IConfiguration configuration)
    {
        var options = AiOptions.From(configuration).OffWithoutKey(configuration);
        services.AddSingleton(options)
            .AddSingleton(PromptCatalog.Embedded)
            .AddKeyedSingleton(AiGateway.ClientKey, (services, _) => ModelClients.Create(
                options, AiOptions.ApiKey(configuration, options.Mode), services.GetRequiredService<PromptCatalog>(), services.GetRequiredService<TimeProvider>()))
            .AddKeyedSingleton(AiGateway.ClientKey, (services, _) => ModelClients.CreateEmbeddings(
                options, AiOptions.ApiKey(configuration, options.Mode), services.GetRequiredService<TimeProvider>()))
            .AddModuleDbContext<AiDbContext>(AiDbContext.Schema)
            .AddScoped<AiStore>()
            .AddScoped<IAiCallLog, AiCallLog>()
            .AddScoped<IFeatureSwitches, FeatureSwitches>()
            .AddScoped<IAiGateway, AiGateway>()
            .AddScoped<IAiCalls, AiCalls>()
            .AddSingleton(_ => Protocol.ProtocolCorpus.Embedded) // loaded on first use: a bad corpus never stops triage starting
            .AddScoped<Protocol.ProtocolSearch>()
            .AddScoped<Protocol.ProtocolAssistant>()
            .AddScoped<IProtocolPassages, Protocol.ProtocolPassages>()
            .AddSingleton<ITextMasker, Protocol.TextMasker>()
            .AddScoped<Data.DataAssistant>()
            .AddHostedService<OptionalSettingsCheck>();
        return services;
    }

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapAiModule(this IEndpointRouteBuilder api)
    {
        AiEndpoints.Map(api);
        Protocol.ProtocolEndpoints.Map(api);
        Voice.VoiceEndpoints.Map(api);
        Data.DataEndpoints.Map(api);
        return api;
    }
}
