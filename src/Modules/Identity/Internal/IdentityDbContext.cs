using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Identity.Internal;

internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "identity";

    public DbSet<Staff> Staff => Set<Staff>();

    public DbSet<StaffRole> StaffRoles => Set<StaffRole>();

    public DbSet<Device> Devices => Set<Device>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Staff>(staff =>
        {
            staff.ToTable("staff");
            staff.HasIndex(s => s.UserName).IsUnique();
            staff.Property(s => s.CreatedAt).HasDefaultValueSql("now()");
        });
        modelBuilder.Entity<StaffRole>(role =>
        {
            role.ToTable("staff_role", table => table.HasCheckConstraint("ck_staff_role_role",
                "role in ('DEO', 'Nurse', 'Doctor', 'HospitalManager', 'PI', 'Coordinator', 'ClinicalArchitect', 'Biostatistician', 'Analyst', 'FieldCoordinator', 'Admin')"));
            role.HasOne<Staff>().WithMany().HasForeignKey(r => r.StaffId).OnDelete(DeleteBehavior.Restrict);
            role.HasIndex(r => new { r.SiteId, r.Role });
            role.Property(r => r.CreatedAt).HasDefaultValueSql("now()");
        });
        modelBuilder.Entity<Device>(device =>
        {
            device.ToTable("device", table => table.HasCheckConstraint("ck_device_kind",
                "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop')"));
            device.HasIndex(d => d.SiteId);
            device.Property(d => d.CreatedAt).HasDefaultValueSql("now()");
        });
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class IdentityDbContextDesignTimeFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    public IdentityDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<IdentityDbContext>(IdentityDbContext.Schema));
}
