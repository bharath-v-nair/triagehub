using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Platform;

public static class PlatformRegistration
{
    /// <summary>
    /// Clock, ids, actor, audit writer, outbox and its dispatcher, problem details, and the <c>platform</c> schema
    /// (review N6). Tests register their own <see cref="TimeProvider"/> or <see cref="IIdGenerator"/> first to replace them.
    /// <c>Outbox__Enabled=false</c> stops the background dispatcher (tests run it by hand); <c>Outbox__Listen=false</c> leaves
    /// it on the poll alone, for a database behind a transaction pooler (LISTEN needs a direct connection, ADR 0015 S6).
    /// </summary>
    public static IServiceCollection AddPlatform(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IIdGenerator, UuidV7Generator>();
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new UtcDateTimeOffsetConverter()));
        services.TryAddScoped<RequestActor>();
        services.TryAddScoped<RequestSession>();
        services.AddCommandAuthor();
        services.TryAddSingleton<RateLimits>();
        services.Configure<ForwardedHeadersOptions>(options => ConfigureForwardedHeaders(options, configuration));
        services.TryAddScoped<AuditWriter>();
        services.TryAddScoped<Outbox>();
        services.TryAddScoped<SyncConflicts>();
        services.TryAddSingleton<OutboxDispatcher>();
        if (configuration.GetValue("Outbox:Enabled", true))
        {
            services.AddSingleton<OutboxWake>();
            services.AddHostedService<OutboxDispatcherService>();
            if (configuration.GetValue("Outbox:Listen", true))
            {
                services.AddHostedService<OutboxListener>();
            }
        }

        services.AddModuleDbContext<PlatformDbContext>(PlatformDbContext.Schema);
        services.AddExceptionHandler<DatabaseUnavailableHandler>();
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier);
        return services;
    }

    // Trust X-Forwarded-For only from the proxies named in Proxies:KnownProxies / Proxies:KnownNetworks (S21);
    // with none named, the connection's own address is the client, so a spoofed header changes nothing.
    private static void ConfigureForwardedHeaders(ForwardedHeadersOptions options, IConfiguration configuration)
    {
        var proxies = configuration.GetSection("Proxies:KnownProxies").Get<string[]>() ?? [];
        var networks = configuration.GetSection("Proxies:KnownNetworks").Get<string[]>() ?? [];
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in proxies)
        {
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        }

        foreach (var network in networks)
        {
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        }

        // With nothing listed the middleware would trust every sender, so it is switched off instead.
        options.ForwardedHeaders = proxies.Length + networks.Length == 0 ? ForwardedHeaders.None : ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    }

    /// <summary>RFC 9457 problem details for unhandled exceptions (no exception text; 503 for a lost database connection, else 500) and for empty error responses such as 404.</summary>
    public static IApplicationBuilder UsePlatformErrors(this IApplicationBuilder app) => app.UseExceptionHandler().UseStatusCodePages();
}
