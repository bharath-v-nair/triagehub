using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Identity.Internal;

internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "identity";

    public DbSet<Staff> Staff => Set<Staff>();

    public DbSet<StaffRole> StaffRoles => Set<StaffRole>();

    public DbSet<Device> Devices => Set<Device>();

    public DbSet<DeviceSession> DeviceSessions => Set<DeviceSession>();

    public DbSet<DeviceEnrolment> DeviceEnrolments => Set<DeviceEnrolment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Staff>(staff =>
        {
            staff.ToTable("staff");
            staff.HasIndex(s => s.UserName).IsUnique();
            staff.Property(s => s.PasswordHash).IsIdentifying();
            staff.Property(s => s.TotpSecret).IsIdentifying();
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
                "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop', 'wall_board')"));
            device.HasIndex(d => d.SiteId);
            device.HasIndex(d => d.CredentialHash).IsUnique();
            device.Property(d => d.CredentialHash).IsIdentifying();
            device.Property(d => d.CreatedAt).HasDefaultValueSql("now()");
        });
        modelBuilder.Entity<DeviceSession>(session =>
        {
            session.ToTable("device_session");
            session.HasOne<Device>().WithMany().HasForeignKey(d => d.DeviceId).OnDelete(DeleteBehavior.Restrict);
            session.HasOne<Staff>().WithMany().HasForeignKey(d => d.StaffId).OnDelete(DeleteBehavior.Restrict);
            session.HasIndex(d => d.TokenHash).IsUnique();
            session.HasIndex(d => new { d.DeviceId, d.StaffId }).IsUnique().HasFilter("ended_at is null");
            // Secrets: kept out of the audit log (stored as [identifying]).
            session.HasIndex(d => d.ToolTokenHash).IsUnique();
            session.Property(d => d.TokenHash).IsIdentifying();
            session.Property(d => d.ToolTokenHash).IsIdentifying();
            session.Property(d => d.PinHash).IsIdentifying();
            session.Property(d => d.OfflinePublicKey).IsIdentifying();
            session.Property(d => d.CreatedAt).HasDefaultValueSql("now()");
        });
        modelBuilder.Entity<DeviceEnrolment>(enrolment =>
        {
            enrolment.ToTable("device_enrolment", table => table.HasCheckConstraint("ck_device_enrolment_kind",
                "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop', 'wall_board')"));
            enrolment.HasIndex(e => e.CodeHash);
            enrolment.Property(e => e.CodeHash).IsIdentifying();
            enrolment.Property(e => e.SecretHash).IsIdentifying();
            enrolment.Property(e => e.CreatedAt).HasDefaultValueSql("now()");
        });
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class IdentityDbContextDesignTimeFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    public IdentityDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<IdentityDbContext>(IdentityDbContext.Schema));
}
