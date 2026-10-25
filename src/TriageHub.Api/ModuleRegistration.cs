using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Audit;
using TriageHub.Modules.Board;
using TriageHub.Modules.Identity;
using TriageHub.Modules.Integration;
using TriageHub.Modules.Ops;
using TriageHub.Modules.Registration;
using TriageHub.Modules.Rules;
using TriageHub.Modules.Triage;
using TriageHub.Modules.Trial;

namespace TriageHub.Api;

/// <summary>
/// The only place the host knows about modules. Each module adds its own services and endpoints
/// through its <c>Add…Module</c> / <c>Map…Module</c> methods, so module work never edits <c>Program.cs</c>.
/// </summary>
internal static class ModuleRegistration
{
    public static IServiceCollection AddModules(this IServiceCollection services, IConfiguration configuration) => services
        .AddIdentityModule(configuration)
        .AddRegistrationModule(configuration)
        .AddTriageModule(configuration)
        .AddRulesModule(configuration)
        .AddBoardModule(configuration)
        .AddTrialModule(configuration)
        .AddAuditModule(configuration)
        .AddIntegrationModule(configuration)
        .AddOpsModule(configuration);

    public static IEndpointRouteBuilder MapModules(this IEndpointRouteBuilder app)
    {
        app.MapHealthEndpoints();

        // Every API endpoint runs in one request transaction (ADR 0015 B8); health endpoints do not.
        // Every write needs an Idempotency-Key (ADR 0005) unless it opts out with AllowWithoutIdempotencyKey.
        var api = app.MapGroup("/api/v1").RequireRequestTransaction().RequireIdempotency();
        api.MapIdentityModule()
            .MapRegistrationModule()
            .MapTriageModule()
            .MapRulesModule()
            .MapBoardModule()
            .MapTrialModule()
            .MapAuditModule()
            .MapIntegrationModule()
            .MapOpsModule();
        return app;
    }
}
