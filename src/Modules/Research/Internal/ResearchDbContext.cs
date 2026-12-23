using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Research.Internal;

/// <summary>Owns the module's migrations; the module reads and writes with SQL, because its work is set-based.</summary>
internal sealed class ResearchDbContext(DbContextOptions<ResearchDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "research";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to build the migration bundle.</summary>
internal sealed class ResearchDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ResearchDbContext>
{
    public ResearchDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<ResearchDbContext>(ResearchDbContext.Schema));
}
