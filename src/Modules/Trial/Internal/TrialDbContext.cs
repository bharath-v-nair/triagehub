using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Trial.Internal;

internal sealed class TrialDbContext(DbContextOptions<TrialDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "trial";

    public DbSet<Site> Sites => Set<Site>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Site>(site =>
        {
            site.ToTable("site");
            site.HasIndex(s => s.Code).IsUnique();
            site.Property(s => s.CreatedAt).HasDefaultValueSql("now()");
        });
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Site>().Property(s => s.OpVolume2023).HasColumnName("op_volume_2023");
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class TrialDbContextDesignTimeFactory : IDesignTimeDbContextFactory<TrialDbContext>
{
    public TrialDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<TrialDbContext>(TrialDbContext.Schema));
}
