using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Paper.Internal;

/// <summary>Owns the module's migrations; the module reads and writes with SQL.</summary>
internal sealed class PaperDbContext(DbContextOptions<PaperDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "paper";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to build the migration bundle.</summary>
internal sealed class PaperDbContextDesignTimeFactory : IDesignTimeDbContextFactory<PaperDbContext>
{
    public PaperDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<PaperDbContext>(PaperDbContext.Schema));
}
