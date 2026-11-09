using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Trial.Internal;

internal sealed class TrialDbContext(DbContextOptions<TrialDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "trial";

    public DbSet<Site> Sites => Set<Site>();

    public DbSet<SiteModePeriod> Periods => Set<SiteModePeriod>();

    /// <summary>Daily rollups (CONTEXT.md): one closed day at one site.</summary>
    public DbSet<SiteDaySummary> Rollups => Set<SiteDaySummary>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Site>(site =>
        {
            site.ToTable("site");
            site.HasIndex(s => s.Code).IsUnique();
            site.Property(s => s.CreatedAt).HasDefaultValueSql("now()");
        });
        modelBuilder.Entity<SiteModePeriod>(period =>
        {
            period.ToTable("site_mode_period", t =>
            {
                t.HasCheckConstraint("ck_site_mode_period_mode", "planned_mode in ('control', 'transition', 'triagehub', 'training')");
                t.HasCheckConstraint("ck_site_mode_period_dates", "planned_ends_on >= planned_starts_on");
            });
            period.HasKey(p => new { p.SiteId, p.PeriodIndex });
            period.HasOne<Site>().WithMany().HasForeignKey(p => p.SiteId);
        });
        modelBuilder.Entity<SiteDaySummary>(day =>
        {
            day.ToTable("site_day_summary", t =>
            {
                t.HasCheckConstraint("ck_site_day_summary_counts",
                    "triaged between 0 and arrivals and complete between 0 and arrivals and retriage_on_time between 0 and retriage_due");
                t.HasCheckConstraint("ck_site_day_summary_mode", "site_mode in ('control', 'transition', 'triagehub', 'training')");
            });
            day.HasKey(d => new { d.SiteId, d.Day });
            day.HasOne<Site>().WithMany().HasForeignKey(d => d.SiteId);
            day.Property(d => d.CreatedAt).HasDefaultValueSql("now()");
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
