using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Trial.Internal.Practice;
using TriageHub.Modules.Trial.Internal.Readiness;

namespace TriageHub.Modules.Trial.Internal;

internal sealed class TrialDbContext(DbContextOptions<TrialDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "trial";

    public DbSet<Site> Sites => Set<Site>();

    public DbSet<SiteModePeriod> Periods => Set<SiteModePeriod>();

    public DbSet<ScheduleChange> Changes => Set<ScheduleChange>();

    /// <summary>Daily rollups (CONTEXT.md): one closed day at one site.</summary>
    public DbSet<SiteDaySummary> Rollups => Set<SiteDaySummary>();

    public DbSet<PracticeAttempt> PracticeAttempts => Set<PracticeAttempt>();

    public DbSet<NetworkCheck> NetworkChecks => Set<NetworkCheck>();

    public DbSet<ReadinessDecision> ReadinessDecisions => Set<ReadinessDecision>();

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
        modelBuilder.Entity<ScheduleChange>(change =>
        {
            change.ToTable("schedule_change", t =>
            {
                t.HasCheckConstraint("ck_schedule_change_kind", "kind in ('plan', 'actual')");
                t.HasCheckConstraint("ck_schedule_change_status", "status in ('pending', 'approved', 'rejected', 'withdrawn')");
                t.HasCheckConstraint("ck_schedule_change_reason",
                    "reason_code in ('as_planned', 'site_not_ready', 'training_incomplete', 'staff_shortage', 'technical_problem', 'approval_delay', 'date_correction', 'other')");
                t.HasCheckConstraint("ck_schedule_change_note", "char_length(note) <= 300 and (reason_code <> 'other' or note is not null)");
                t.HasCheckConstraint("ck_schedule_change_decided", "(status = 'pending') = (decided_at is null) and (decided_at is null) = (decided_by is null)");
                t.HasCheckConstraint("ck_schedule_change_second_person",
                    "case status when 'pending' then true when 'withdrawn' then decided_by = requested_by else decided_by <> requested_by end");
            });
            change.Property(c => c.Note).IsIdentifying(); // free text: the audit row says that it is there, not what it says
            change.HasOne<Site>().WithMany().HasForeignKey(c => c.SiteId);
            change.HasIndex(c => new { c.SiteId, c.Kind }).IsUnique().HasFilter("status = 'pending'").HasDatabaseName("ux_schedule_change_pending");
        });
        modelBuilder.Entity<PracticeAttempt>(attempt =>
        {
            attempt.ToTable("practice_attempt", t =>
            {
                t.HasCheckConstraint("ck_practice_attempt_zones", "expected_zone in ('red', 'yellow', 'green') and chosen_zone in ('red', 'yellow', 'green')");
                t.HasCheckConstraint("ck_practice_attempt_passed", "passed = (chosen_zone = expected_zone and cardinality(wrong_fields) = 0)");
            });
            attempt.HasOne<Site>().WithMany().HasForeignKey(a => a.SiteId);
            attempt.HasIndex(a => new { a.SiteId, a.StaffId });
        });
        modelBuilder.Entity<NetworkCheck>(check =>
        {
            check.ToTable("network_check", t => t.HasCheckConstraint("ck_network_check_counts", "sent > 0 and failed between 0 and sent and p95_ms >= 0"));
            check.HasOne<Site>().WithMany().HasForeignKey(c => c.SiteId);
            check.HasIndex(c => new { c.SiteId, c.DeviceId, c.At });
        });
        modelBuilder.Entity<ReadinessDecision>(decision =>
        {
            decision.ToTable("readiness_decision", t => t.HasCheckConstraint(
                "ck_readiness_decision_note", "char_length(note) <= 300 and (not ready or cardinality(open_facts) = 0 or note is not null)"));
            decision.Property(d => d.Note).IsIdentifying(); // free text: the audit row says that it is there, not what it says
            decision.HasOne<Site>().WithMany().HasForeignKey(d => d.SiteId);
            decision.HasIndex(d => new { d.SiteId, d.DecidedAt });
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
