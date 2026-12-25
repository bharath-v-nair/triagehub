using Microsoft.AspNetCore.SignalR;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai;
using TriageHub.Modules.Audit;
using TriageHub.Modules.Board;
using TriageHub.Modules.Handover;
using TriageHub.Modules.Identity;
using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Integration;
using TriageHub.Modules.Ops;
using TriageHub.Modules.Paper;
using TriageHub.Modules.Registration;
using TriageHub.Modules.Reporting;
using TriageHub.Modules.Research;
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
        .AddOpsModule(configuration)
        .AddAiModule(configuration)
        .AddResearchModule(configuration)
        .AddReportingModule(configuration)
        .AddHandoverModule(configuration)
        .AddPaperModule(configuration);

    public static IServiceCollection AddLiveHub(this IServiceCollection services) => services.AddSignalR().Services
        .AddSingleton<LiveConnections>()
        .AddSingleton<ILiveConnectionCloser>(sp => sp.GetRequiredService<LiveConnections>())
        .AddSingleton<ILiveConnectionCount>(sp => sp.GetRequiredService<LiveConnections>())
        .AddSingleton<IChangePublisher, LiveChangePublisher>()
        .AddHostedService<LiveConnectionWatcher>();

    public static IEndpointRouteBuilder MapModules(this IEndpointRouteBuilder app)
    {
        app.MapHealthEndpoints();

        // Every API endpoint runs in one request transaction (ADR 0015 B8); health endpoints do not.
        // Every write needs an Idempotency-Key (ADR 0005) unless it opts out with AllowWithoutIdempotencyKey.
        // Every API call needs a registered device and a signed-in session unless it says otherwise, and every write the XSRF header.
        var api = app.MapGroup("/api/v1").RequireSession().RequireCsrf().RequireRequestTransaction().RequireIdempotency();
        api.MapIdentityModule()
            .MapRegistrationModule()
            .MapTriageModule()
            .MapRulesModule()
            .MapBoardModule()
            .MapTrialModule()
            .MapAuditModule()
            .MapIntegrationModule()
            .MapOpsModule()
            .MapAiModule()
            .MapResearchModule()
            .MapReportingModule()
            .MapHandoverModule()
            .MapPaperModule();

        app.MapHandoverMcp();

        // The hub is outside the group: no request transaction for a long-lived connection (see LiveHub).
        // For anyone, so it stands outside the group: no cookie, and no connection from the pool that the staff's screens need (ADR 0050).
        app.MapPublicFigures();
        app.MapHub<LiveHub>("/api/v1/hubs/live").RequireSession().AllowDisplay().RequireCsrf().AllowHubFrames();
        return app;
    }
}
