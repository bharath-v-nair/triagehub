using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Handover.Internal;

/// <summary>Owns the module's migrations; the module reads and writes with SQL.</summary>
internal sealed class HandoverDbContext(DbContextOptions<HandoverDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "handover";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to build the migration bundle.</summary>
internal sealed class HandoverDbContextDesignTimeFactory : IDesignTimeDbContextFactory<HandoverDbContext>
{
    public HandoverDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<HandoverDbContext>(HandoverDbContext.Schema));
}
