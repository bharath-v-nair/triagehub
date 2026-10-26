using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Registration.Internal;

internal sealed class RegistrationDbContext(DbContextOptions<RegistrationDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "registration";

    public DbSet<Patient> Patients => Set<Patient>();

    public DbSet<Arrival> Arrivals => Set<Arrival>();

    public DbSet<PatientIdentityLink> Links => Set<PatientIdentityLink>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Patient>(patient =>
        {
            // No store-generated columns: the insert must not use RETURNING, which would need the select policy before the arrival exists.
            patient.ToTable("patient", table =>
            {
                table.HasCheckConstraint("ck_patient_sex", "sex in ('male', 'female', 'other')");
                table.HasCheckConstraint("ck_patient_uhid_source", "uhid_source in ('ehealth_search', 'linked_later')");
                table.HasCheckConstraint("ck_patient_age_present", "birth_date is not null or age_estimate_years is not null");
                table.HasCheckConstraint("ck_patient_name_present", "is_unknown or name is not null");
            });
            patient.Property(p => p.Id).ValueGeneratedNever();
            patient.HasIndex(p => p.Uhid).IsUnique().HasFilter("uhid is not null");
            patient.Property(p => p.Uhid).IsIdentifying();
            patient.Property(p => p.Name).IsIdentifying();
            patient.Property(p => p.BirthDate).IsIdentifying();
            patient.Property(p => p.Phone).IsIdentifying();
            patient.Property(p => p.Address).IsIdentifying();
            patient.Property(p => p.IdentifyingMarks).IsIdentifying();
        });
        modelBuilder.Entity<Arrival>(arrival =>
        {
            arrival.ToTable("arrival", table =>
            {
                table.HasCheckConstraint("ck_arrival_mode", "mode_of_arrival in ('walk_in', 'ambulance', 'referral', 'police', 'other')");
                table.HasCheckConstraint("ck_arrival_phone_skip", "phone_skip_reason in ('no_phone', 'unconscious', 'refused', 'not_known')");
                table.HasCheckConstraint("ck_arrival_address_skip", "address_skip_reason in ('no_phone', 'unconscious', 'refused', 'not_known')");
            });
            arrival.Property(a => a.Id).ValueGeneratedNever();
            arrival.HasOne<Patient>().WithMany().HasForeignKey(a => a.PatientId).OnDelete(DeleteBehavior.Restrict);
            arrival.HasIndex(a => new { a.PatientId, a.ArrivedAt });
            arrival.HasIndex(a => new { a.SiteId, a.TokenDay, a.Token }).IsUnique();
            arrival.Property(a => a.BroughtByName).IsIdentifying();
            arrival.Property(a => a.GuardianName).IsIdentifying();
        });
        modelBuilder.Entity<PatientIdentityLink>(link =>
        {
            link.ToTable("patient_identity_link");
            link.Property(l => l.Id).ValueGeneratedNever();
            link.HasOne<Patient>().WithMany().HasForeignKey(l => l.UnknownPatientId).OnDelete(DeleteBehavior.Restrict);
            link.HasOne<Patient>().WithMany().HasForeignKey(l => l.KnownPatientId).OnDelete(DeleteBehavior.Restrict);
            link.Property(l => l.Reason).IsIdentifying();
            link.Property(l => l.ReverseReason).IsIdentifying();
        });
        modelBuilder.Entity<TokenCounter>(counter =>
        {
            counter.ToTable("token_counter");
            counter.HasKey(c => new { c.SiteId, c.Day });
        });
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class RegistrationDbContextDesignTimeFactory : IDesignTimeDbContextFactory<RegistrationDbContext>
{
    public RegistrationDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<RegistrationDbContext>(RegistrationDbContext.Schema));
}
