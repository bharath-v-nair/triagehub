using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TriageHub.BuildingBlocks.Auditing;

namespace TriageHub.BuildingBlocks.Persistence;

public static class PersistenceRegistration
{
    /// <summary>The pooled data sources and the per-scope <see cref="RequestTransaction"/>.</summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(_ => new DatabaseConnections(configuration));
        services.TryAddScoped<RequestTransaction>();
        return services;
    }

    /// <summary>
    /// Registers a module's DbContext on the request connection, enlisted in the request transaction, with every saved
    /// change audited in that transaction. Resolving it before the request transaction has begun throws.
    /// </summary>
    public static IServiceCollection AddModuleDbContext<TContext>(this IServiceCollection services, string schema)
        where TContext : ModuleDbContext
    {
        services.AddSingleton(new ModuleDatabase(typeof(TContext), schema));
        services.AddScoped(provider =>
        {
            var transaction = provider.GetRequiredService<RequestTransaction>();
            var options = new DbContextOptionsBuilder<TContext>()
                .UseNpgsql(transaction.Connection, npgsql => npgsql.MigrationsHistoryTable(ModuleDatabase.HistoryTable, schema))
                .AddInterceptors(RequestTransactionGuard.Instance, ActivatorUtilities.CreateInstance<AuditInterceptor>(provider))
                .Options;
            var context = ActivatorUtilities.CreateInstance<TContext>(provider, options);
            context.Database.UseTransaction(transaction.Transaction);
            return context;
        });
        return services;
    }

    /// <summary>
    /// Marks a route group as transactional: the request transaction begins before the handler (in
    /// <see cref="UseRequestTransaction"/>) and commits after it, before the response is written. A handler that throws
    /// or returns a 5xx result commits nothing.
    /// </summary>
    public static TBuilder RequireRequestTransaction<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(TransactionalEndpoint.Instance).AddEndpointFilter(async (invocation, next) =>
        {
            var result = await next(invocation);
            if (result is not IStatusCodeHttpResult { StatusCode: >= 500 })
            {
                await invocation.HttpContext.RequestServices.GetRequiredService<RequestTransaction>().CommitAsync(CancellationToken.None);
            }

            return result;
        });

    /// <summary>
    /// Begins the request transaction for transactional endpoints. Place after routing, authentication and the CSRF check,
    /// before the device check and site scope (LLD §2), so unauthenticated requests never hold a connection.
    /// </summary>
    public static IApplicationBuilder UseRequestTransaction(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<TransactionalEndpoint>() is not null)
        {
            await context.RequestServices.GetRequiredService<RequestTransaction>().BeginAsync(context.RequestAborted);
        }

        await next(context);
    });

    private sealed class TransactionalEndpoint
    {
        public static readonly TransactionalEndpoint Instance = new();
    }
}
