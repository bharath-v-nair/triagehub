using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Identity.Internal;

namespace TriageHub.Modules.Identity;

/// <summary>Identity and Devices: staff, roles, devices, device sessions, PINs, display pairing (schema "identity").</summary>
/// <remarks>Other modules see only <c>Contracts</c>; everything else stays <c>internal</c> under <c>Internal</c>.</remarks>
public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<SessionRules>();
        services.AddSingleton<WrongCodes>();
        services.AddSingleton<SystemWork>();
        services.AddScoped<CurrentDevice>();
        services.AddSingleton<Contracts.ISessionValidator, SessionValidator>();
        services.AddScoped<Contracts.IStaffDirectory, StaffDirectory>();
        services.AddScoped<Contracts.IDeviceStatusReader, DeviceStatusReader>();
        services.AddScoped<Contracts.ISiteStaffing, SiteStaffing>();
        services.AddScoped<Contracts.IPinConfirmations, PinConfirmations>();
        services.AddScoped<Contracts.IToolTokens, ToolTokens>();
        return services.AddModuleDbContext<IdentityDbContext>(IdentityDbContext.Schema);
    }

    /// <summary>
    /// Device check, session check, idle check and site scope (LLD §2). Place after <c>UseRequestTransaction</c>: it applies the
    /// site scope to that transaction, and checks the device in a system-role transaction of its own.
    /// </summary>
    public static IApplicationBuilder UseSessions(this IApplicationBuilder app) => app.Use(SessionMiddleware.InvokeAsync);

    /// <param name="api">The <c>/api/v1</c> route group.</param>
    public static IEndpointRouteBuilder MapIdentityModule(this IEndpointRouteBuilder api)
    {
        SessionEndpoints.Map(api);
        DeviceEndpoints.Map(api);
        SetupEndpoints.Map(api);
        StaffDirectory.Map(api);
        if (api.ServiceProvider.GetRequiredService<SessionRules>().DemoMode)
        {
            DemoEndpoints.Map(api);
        }

        if (DevEndpoints.Enabled(api.ServiceProvider.GetRequiredService<IHostEnvironment>(), api.ServiceProvider.GetRequiredService<IConfiguration>()))
        {
            DevEndpoints.Map(api);
        }

        if (api.ServiceProvider.GetRequiredService<IConfiguration>().GetValue("Demo:Enabled", false))
        {
            HostedDemoEndpoints.Map(api);
        }

        return api;
    }
}
