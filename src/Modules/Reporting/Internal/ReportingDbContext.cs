using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>Owns the module's migrations; the module reads and writes with SQL, because its work is set-based.</summary>
internal sealed class ReportingDbContext(DbContextOptions<ReportingDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "reporting";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to build the migration bundle.</summary>
internal sealed class ReportingDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ReportingDbContext>
{
    public ReportingDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<ReportingDbContext>(ReportingDbContext.Schema));
}
