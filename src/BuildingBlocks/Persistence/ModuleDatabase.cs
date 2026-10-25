using Microsoft.EntityFrameworkCore;

namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>
/// A module's DbContext and schema, registered by <see cref="PersistenceRegistration.AddModuleDbContext{TContext}"/>.
/// Migration tooling uses it to build a context on its own connection (the owner role), outside any request.
/// </summary>
public sealed record ModuleDatabase(Type ContextType, string Schema)
{
    public const string HistoryTable = "__ef_migrations_history";

    public DbContext CreateForMigrations(string ownerConnectionString) =>
        (DbContext)Activator.CreateInstance(ContextType, Options(ContextType, Schema, ownerConnectionString), null)!;

    /// <summary>Options for design-time tools (<c>dotnet ef</c>); the bundle's <c>--connection</c> replaces the placeholder.</summary>
    public static DbContextOptions<TContext> DesignTimeOptions<TContext>(string schema) where TContext : ModuleDbContext =>
        (DbContextOptions<TContext>)Options(typeof(TContext), schema, "Host=localhost;Database=triagehub;Username=triagehub_owner");

    private static DbContextOptions Options(Type contextType, string schema, string connectionString)
    {
        var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(contextType))!;
        return builder.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(HistoryTable, schema)).Options;
    }
}
